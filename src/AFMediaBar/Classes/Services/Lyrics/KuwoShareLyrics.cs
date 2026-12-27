using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Lyrics;

internal static class KuwoShareLyrics
{
    internal const string SourceName = "KuwoShare";
    private const int MaxBytes = 512 * 1024;
    private static readonly Regex Link = new(
        @"\Ahttps://(?:www\.|m\.)?kuwo\.cn/(?:play_detail|yinyue|h5app/single|newh5app/play_detail)/(?<id>[1-9][0-9]{0,19})/?(?:[?#][^\r\n]*)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool IsSource(string source) =>
        MediaSourceKindPolicy.MatchesSourceId(source, MediaSourceKindPolicy.KuwoIdFragments);

    internal static bool TryTrackId(string? input, out string id)
    {
        id = "";
        foreach (var candidate in ShareLinkExtractor.ExtractHttpsCandidates(input))
        {
            var match = Link.Match(candidate);
            if (!match.Success)
                continue;
            id = match.Groups["id"].Value;
            return true;
        }
        return false;
    }

    internal static Task<LyricsResult?> FetchAsync(
        string? input, MediaSnapshot snapshot, CancellationToken cancellationToken, LyricsRequest? options = null) =>
        FetchAsync(LyricsHttpClients.SharePage, input, snapshot, cancellationToken, options);

    internal static async Task<LyricsResult?> FetchAsync(
        HttpClient client, string? input, MediaSnapshot snapshot, CancellationToken cancellationToken, LyricsRequest? options = null)
    {
        if (!TryTrackId(input, out var id) || !snapshot.IsConnected || !IsSource(snapshot.SourceId) ||
            !double.IsFinite(snapshot.Duration) || snapshot.Duration <= 0)
            return null;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var response = await client.GetAsync(
                $"https://m.kuwo.cn/newh5/singles/songinfoandlrc?musicId={id}",
                HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (!LyricsHttpClients.IsSuccessfulShareResponse(response) || response.Content.Headers.ContentLength > MaxBytes)
                return null;
            await using var body = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            var buffer = new byte[8192];
            int count;
            while ((count = await body.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false)) > 0)
            {
                if (bytes.Length + count > MaxBytes) return null;
                bytes.Write(buffer, 0, count);
            }
            deadline.Token.ThrowIfCancellationRequested();
            return Parse(bytes.ToArray(), snapshot, id, options);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal static LyricsResult? Parse(ReadOnlyMemory<byte> bytes, MediaSnapshot snapshot, string id, LyricsRequest? options = null)
    {
        if (!snapshot.IsConnected || !IsSource(snapshot.SourceId) || !double.IsFinite(snapshot.Duration) ||
            snapshot.Duration <= 0 || bytes.Length > MaxBytes)
            return null;
        using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
        var root = json.RootElement;
        if (!Number(root, "status", out var status) || status != 200 || !Get(root, "data", out var data) ||
            !Get(data, "songinfo", out var song) || !Get(data, "lrclist", out var lines) ||
            lines.ValueKind != JsonValueKind.Array || lines.GetArrayLength() is < 2 or > 1000)
            return null;
        var returnedId = Scalar(song, "id");
        var recordingId = Scalar(song, "musicrId");
        if ((returnedId is null && recordingId is null) || (returnedId is not null && returnedId != id) ||
            (recordingId is not null && recordingId != id && recordingId != "MUSIC_" + id) ||
            !Same(Scalar(song, "songName"), snapshot.Title) || !SameArtists(Scalar(song, "artist"), snapshot.Artist, options?.ArtistSeparators) ||
            !Number(song, "duration", out var duration) || duration <= 0 || duration > 86400 || KuwoClientControls.ResolveLyricsDurationHint(snapshot.Duration) is { } hint && Math.Abs(duration - hint) > 2)
            return null;

        var lrc = new StringBuilder();
        var translation = new StringBuilder();
        long last = -1;
        bool hasTranslation = false;
        foreach (var row in lines.EnumerateArray().OrderBy(row => Number(row, "time", out var time) ? time : -1))
        {
            if (!Number(row, "time", out var seconds) || seconds < 0 ||
                seconds > duration ||
                Scalar(row, "lineLyric")?.Trim() is not { Length: > 0 and <= 1024 } line ||
                line.Any(char.IsControl) || line.StartsWith('['))
                continue;
            long stamp = (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
            if (stamp < last || LyricPlaceholderPolicy.IsPlaceholder(line)) continue;
            if (stamp == last && hasTranslation)
            {
                translation.Length--;
                translation.Append(" / ").Append(line).Append('\n');
                continue;
            }
            hasTranslation = stamp == last;
            (hasTranslation ? translation : lrc).Append(FormattableString.Invariant($"[{stamp / 60000:00}:{stamp / 1000 % 60:00}.{stamp % 1000:000}]{line}\n"));
            last = stamp;
        }
        var request = options ?? new LyricsRequest(snapshot.Title, snapshot.Artist, "", snapshot.Duration, null);
        var doc = LyricsTextParser.Parse(lrc.ToString(), translation.Length == 0 ? null : translation.ToString(),
            request: request, durationSeconds: duration, filterInfoLines: request.FilterInfoLines);
        return doc.Lines.Count >= 2 && doc.SyncType >= LyricsSyncType.LineSynced
            ? new LyricsResult(SourceName, doc) { TimingKey = $"{SourceName}:{id}" }
            : null;
    }

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(a.Trim().Normalize(NormalizationForm.FormKC), b.Trim().Normalize(NormalizationForm.FormKC),
            StringComparison.OrdinalIgnoreCase);

    private static bool SameArtists(string? a, string? b, IReadOnlyList<string>? separators)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;
        if (Same(a, b))
            return true;
        if (separators is not null && QQMusicDesktopCatalog.MatchArtists(ArtistSeparatorPolicy.Split(a, separators),
                ArtistSeparatorPolicy.Split(b, separators), Same)) return true;
        var left = ArtistTokens(a);
        var right = ArtistTokens(b);
        return left.Length > 0 && left.Length == right.Length &&
            left.SequenceEqual(right, StringComparer.OrdinalIgnoreCase);
    }

    private static string[] ArtistTokens(string value) =>
        value.Normalize(NormalizationForm.FormKC)
            .Split(['/', '／', '&', '、', ',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries)
            .Select(static part => part.Trim())
            .Where(static part => part.Length > 0)
            .OrderBy(static part => part, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static bool Get(JsonElement value, string name, out JsonElement property)
    {
        property = default;
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out property);
    }

    private static string? Scalar(JsonElement value, string name) =>
        Get(value, name, out var property) ? property.ValueKind switch
        {
            JsonValueKind.Number => property.GetRawText(),
            JsonValueKind.String => property.GetString(),
            _ => null
        } : null;

    private static bool Number(JsonElement value, string name, out double number) =>
        double.TryParse(Scalar(value, name), NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
        double.IsFinite(number);
}
