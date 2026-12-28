using System.IO;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Windows.Media;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// MyPlayerGO 的视频也报告 Music。只在媒体变更时查证当前音轨，不缓存跨曲判断。
/// MyPlayerGO reports Music for videos too. Check the current file on metadata changes only.
/// </summary>
internal static partial class MyPlayerGoAudio
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly SemaphoreSlim LyricsGate = new(1, 1);
    internal enum Evidence { Unknown, Unavailable, Audio, Rejected }

    internal static bool IsSource(string? sourceId) =>
        string.Equals(sourceId, "WhiteBr1ck.MyPlayerGO", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(sourceId, "MyPlayerGO.exe", StringComparison.OrdinalIgnoreCase) ||
        (sourceId is { Length: > 3 } && char.IsAsciiLetter(sourceId[0]) && sourceId[1] == ':' &&
         sourceId[2] is '\\' or '/' && string.Equals(Path.GetFileName(sourceId), "MyPlayerGO.exe", StringComparison.OrdinalIgnoreCase));

    internal static async Task<bool> IsMusicAsync(string? sourceId, MediaPlaybackType? playbackType, string? title,
        string? artist, string? album, CancellationToken cancellationToken = default)
    {
        if (!IsSource(sourceId) || string.IsNullOrWhiteSpace(title) ||
            playbackType is not (null or MediaPlaybackType.Music) || cancellationToken.IsCancellationRequested) return false;

        var evidence = await QueryAsync(title, Gate, cancellationToken).ConfigureAwait(false);
        return !cancellationToken.IsCancellationRequested && Accept(evidence, playbackType, artist, album);
    }

    internal static async Task<LyricsResult?> FindLyricsAsync(LyricsRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsSource(request.SourceAppId) || string.IsNullOrWhiteSpace(request.Title)) return null;
        LyricsResult? result = null;
        var evidence = await QueryAsync(request.Title, LyricsGate, token, tags => result = ReadLyrics(tags, request))
            .ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return evidence == Evidence.Audio ? result : null;
    }

    private static string? TagValue(JsonElement tags, string key)
    {
        foreach (var item in tags.EnumerateObject())
            if (item.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && item.Value.ValueKind == JsonValueKind.String)
                return item.Value.GetString();
        return null;
    }

    internal static LyricsResult? ReadLyrics(JsonElement tags, LyricsRequest request)
    {
        // A replacement file may have the same display title. Never accept a conflicting album or performer.
        static bool Same(string a, string b) => a.Trim().Equals(b.Trim(), StringComparison.OrdinalIgnoreCase);
        if (TagValue(tags, "title") is { Length: > 0 } title && !SameTitle(request.Title, title)) return null;
        if (TagValue(tags, "album") is { Length: > 0 } album && !string.IsNullOrWhiteSpace(request.Album) &&
            !Same(album, request.Album)) return null;
        if (TagValue(tags, "artist") is { Length: > 0 } artist && !string.IsNullOrWhiteSpace(request.Artist) &&
            !Same(artist, request.Artist) &&
            !QQMusicDesktopCatalog.MatchArtists(ArtistSeparatorPolicy.Split(request.Artist, request.ArtistSeparators),
                ArtistSeparatorPolicy.Split(artist, request.ArtistSeparators), Same)) return null;
        return MusicPlayer2LocalLyrics.ReadPlayerTags(tags.EnumerateObject()
            .Where(item => item.Value.ValueKind == JsonValueKind.String && MusicPlayer2LocalLyrics.IsLyricsField(item.Name))
            .Select(item => item.Value.GetString()!), request);
    }

    private static async Task<Evidence> QueryAsync(string title, SemaphoreSlim gate, CancellationToken cancellationToken,
        Action<JsonElement>? onVerifiedTags = null)
    {
        try
        {
            if (!await gate.WaitAsync(180, cancellationToken).ConfigureAwait(false)) return Evidence.Rejected;
            // A blocked native call must retain the only slot until the worker actually returns.
            var worker = Task.Run(async () =>
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(220);
                    var result = await ProbeAsync(title, timeout.Token, onVerifiedTags).ConfigureAwait(false);
                    return timeout.IsCancellationRequested ? Evidence.Rejected : result;
                }
                catch (Exception) { return Evidence.Rejected; } // Never log player metadata or pipe contents.
                finally { gate.Release(); }
            });
            return await worker.WaitAsync(TimeSpan.FromMilliseconds(300), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException) { return Evidence.Rejected; }
    }

    // MyPlayerGO v0.2.1 mediaObserve only fills these tags for audio. Never override video or stale IPC.
    internal static bool Accept(Evidence evidence, MediaPlaybackType? type, string? artist, string? album) =>
        type is null or MediaPlaybackType.Music && (evidence == Evidence.Audio ||
        (evidence == Evidence.Unavailable && type == MediaPlaybackType.Music &&
        (!string.IsNullOrWhiteSpace(artist) || !string.IsNullOrWhiteSpace(album))));

    internal static bool AudioTracks(JsonElement tracks)
    {
        if (tracks.ValueKind != JsonValueKind.Array) return false;
        bool audio = false;
        foreach (var track in tracks.EnumerateArray())
        {
            if (track.ValueKind != JsonValueKind.Object || !track.TryGetProperty("type", out var type)) return false;
            if (type.ValueKind != JsonValueKind.String) return false;
            switch (type.GetString())
            {
                case "audio": audio = true; break;
                case "sub": break;
                case "video":
                    if (!(track.TryGetProperty("image", out var image) && image.ValueKind == JsonValueKind.True ||
                          track.TryGetProperty("albumart", out var art) && art.ValueKind == JsonValueKind.True))
                        return false; // Even an unselected moving-picture track makes this video.
                    break;
                default: return false;
            }
        }
        return audio;
    }

    // The title sent to SMTC can be the display name without its extension or the embedded song title.
    internal static bool SameTitle(string expected, string? current)
    {
        if (string.IsNullOrWhiteSpace(current) || string.IsNullOrWhiteSpace(expected)) return false;
        static string Clean(string text)
        {
            var ext = Path.GetExtension(text).ToLowerInvariant();
            if (ext is ".mp3" or ".flac" or ".m4a" or ".aac" or ".alac" or ".wav" or ".aif" or ".aiff" or
                ".ape" or ".ogg" or ".oga" or ".opus" or ".wma" or ".dsf" or ".dff" or ".wv" or
                ".tak" or ".tta" or ".mpc" or ".mka" or ".mp4")
                text = text[..^ext.Length];
            return string.Join(' ', text.Replace('_', ' ').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
        string name = Clean(expected);
        return name.Length != 0 && name.Equals(Clean(current), StringComparison.OrdinalIgnoreCase);
    }
}
