using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Models;
using Microsoft.International.Converters.TraditionalChineseToSimplifiedConverter;

namespace AFMediaBar.Classes.Services.Lyrics;

/// <summary>按用户指定的文件夹检索本地歌词。/ Searches one opt-in directory without following links or opening remote files.</summary>
internal sealed partial class LocalLyricsFolder(bool recordings = false)
{
    internal const string Provider = "LocalSidecar";
    internal const string Embedded = "LocalEmbedded";
    private const int Limit = 30000;
    private sealed record Item(string Path, string Stem, string? Left, string? Right, string? OriginalStem);
    private sealed record Index(string Directory, long Created, List<Item> Items);
    private Index? _index;
    private readonly SemaphoreSlim _scanning = new(1, 1);

    // Scan file names off the dispatcher. A slow disk cannot hold a player switch or queue more scans.
    internal async Task<IReadOnlyList<LyricsAlternative>> FindAsync(string? directory, LyricsRequest request,
        CancellationToken token, bool refresh)
    {
        token.ThrowIfCancellationRequested();
        if (directory is null || string.IsNullOrWhiteSpace(request.Title)) return [];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        var stop = deadline.Token;
        try { await _scanning.WaitAsync(stop).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return []; }
        var work = Task.Run<IReadOnlyList<LyricsAlternative>>(() =>
        {
            try
            {
                if (!CanRead(directory)) return [];
                var index = _index;
                if (refresh || index is null || index.Directory != directory ||
                    Environment.TickCount64 - index.Created >= 30000)
                    _index = index = BuildIndex(directory, stop);
                return Match(index, request, stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return []; }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException
                                         or NotSupportedException or System.Security.SecurityException) { return []; }
            finally { _scanning.Release(); }
        });
        try
        {
            var result = await work.WaitAsync(stop).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return []; }
    }

    internal static bool CanRead(string path)
    {
        try { return MusicBeeCurrentFile.IsSafeLocalPath(path, directory: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
                                    or NotSupportedException or System.Security.SecurityException) { return false; }
    }

    private Index BuildIndex(string directory, CancellationToken token)
    {
        var matches = new List<Item>();
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 12, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.System,
            MatchCasing = MatchCasing.CaseInsensitive
        };
        foreach (var path in Directory.EnumerateFiles(directory, recordings ? "*" : "*.lrc", options))
        {
            token.ThrowIfCancellationRequested();
            if (recordings && (!MusicPlayer2ClientControls.IsAudioPath(path) ||
                Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))) continue;
            if (matches.Count >= Limit) return new(directory, Environment.TickCount64, []); // Never guess from a partial library.
            var original = Path.GetFileNameWithoutExtension(path);
            // "01 - Track" may have a track number. "50 Cent" is a name. Retain both interpretations.
            var raw = recordings ? TrackNumber().Replace(original, "") : original;
            var parts = (SpacedSeparator().IsMatch(raw) ? SpacedSeparator() : Separator()).Split(raw, 2);
            matches.Add(new(path, Key(raw), parts.Length == 2 ? parts[0] : null,
                parts.Length == 2 ? parts[1] : null, original == raw ? null : Key(original)));
        }
        return new(directory, Environment.TickCount64, matches);
    }

    private static string Key(string value)
    {
        string text = value.Normalize(NormalizationForm.FormKC);
        if (text.AsSpan().IndexOfAnyInRange('\u3400', '\u9fff') >= 0)
            text = ChineseConverter.Convert(text, ChineseConversionDirection.TraditionalToSimplified);
        return string.Concat(text.Where(c => !char.IsWhiteSpace(c)))
            .Replace('İ', 'I').Replace('ı', 'I').Replace("ß", "SS").Replace("ẞ", "SS").ToUpperInvariant();
    }

    // Only offer substituted filenames for metadata that cannot be written
    // literally on Windows. A genuine "A_B" should not also match "AB".
    private static string[] FileKeys(string key)
    {
        var invalid = Path.GetInvalidFileNameChars();
        if (key.IndexOfAny(invalid) < 0) return [key];
        string replacement = string.Concat(key.Select(c => invalid.Contains(c) ? '_' : c));
        string omitted = string.Concat(key.Where(c => !invalid.Contains(c)));
        return omitted.Length == 0 ? [key, replacement] : [key, replacement, omitted];
    }

    [GeneratedRegex(@"\s+[-–—－]\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SpacedSeparator();

    [GeneratedRegex(@"[-–—－]", RegexOptions.CultureInvariant)]
    private static partial Regex Separator();

    [GeneratedRegex(@"^[0-9]{1,3}(?:\s*[-.、]\s*|\s+)(?=\S)", RegexOptions.CultureInvariant)]
    private static partial Regex TrackNumber();

    [GeneratedRegex(@"^\s*\[(ti|ar):([^\]\r\n]{1,512})\]", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Tag();

    private IReadOnlyList<LyricsAlternative> Match(Index index, LyricsRequest request, CancellationToken token)
    {
        string title = Key(request.Title), artist = Key(request.Artist ?? "");
        if (title.Length == 0) return [];
        var titles = FileKeys(title);
        var artists = FileKeys(artist);
        var expected = ArtistSeparatorPolicy.Split(request.Artist, request.ArtistSeparators);
        bool SameArtist(string value) => artists.Contains(Key(value)) ||
            QQMusicDesktopCatalog.MatchArtists(expected, ArtistSeparatorPolicy.Split(value, request.ArtistSeparators),
                (a, b) => FileKeys(Key(a)).Contains(Key(b)));
        var combined = new HashSet<string>(StringComparer.Ordinal);
        foreach (string performer in artists)
            foreach (string song in titles)
            {
                combined.Add(performer + "-" + song);
                combined.Add(song + "-" + performer);
            }
        var found = new List<LyricsAlternative>();
        int inspected = 0;
        foreach (var item in index.Items)
        {
            token.ThrowIfCancellationRequested();
            bool artistMatch = artist.Length > 0 &&
                (combined.Contains(item.Stem) ||
                 item.Left is not null && item.Right is not null &&
                 (titles.Contains(Key(item.Right)) && SameArtist(item.Left) || titles.Contains(Key(item.Left)) && SameArtist(item.Right)));
            if (!artistMatch && !titles.Contains(item.Stem) &&
                !(item.OriginalStem is { } original && (titles.Contains(original) || combined.Contains(original)))) continue;
            if (recordings)
            {
                // The filename is just a shortlist. Never open every audio file in a library,
                // or infer an artist from an untagged recording.
                if (++inspected > 16) return [];
                try
                {
                    var embedded = MusicPlayer2LocalLyrics.ReadEmbeddedRecording(item.Path, request, token);
                    if (!LyricsAlternative.CanDisplay(embedded)) continue;
                    found.Add(new(Embedded, embedded!) { ArtistConfirmed = artist.Length > 0,
                        LocalName = Path.GetRelativePath(index.Directory, item.Path) });
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                {
                    // A disappearing file or a malformed tag must not discard other verified hits.
                }
                continue;
            }
            if (MusicPlayer2LocalLyrics.ReadSidecar(item.Path) is not { } raw) continue;
            bool conflict = false, artistConfirmed = artistMatch;
            foreach (Match tag in Tag().Matches(raw.TrimStart('\uFEFF')))
            {
                string value = Key(tag.Groups[2].Value);
                if (value.Length == 0) continue;
                bool song = string.Equals(tag.Groups[1].Value, "ti", StringComparison.OrdinalIgnoreCase);
                if (!song && artist.Length > 0) artistConfirmed = true;
                if (song ? !titles.Contains(value) : artist.Length > 0 && !SameArtist(tag.Groups[2].Value)) { conflict = true; break; }
            }
            if (conflict) continue;
            var result = MusicPlayer2LocalLyrics.ReadFolderEntry(item.Path, raw, request);
            if (!LyricsAlternative.CanDisplay(result)) continue;
            found.Add(new(Provider, result!) { ArtistConfirmed = artistConfirmed, LocalName = Path.GetRelativePath(index.Directory, item.Path) });
            if (found.Count == 16) break;
        }
        return found.OrderByDescending(a => a.ArtistConfirmed).ThenBy(a => a.LocalName, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
