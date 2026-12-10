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
        @"\Ahttps://(?:www\.|m\.)?kuwo\.cn/(?:play_detail|yinyue)/(?<id>[1-9][0-9]{0,19})/?(?:[?#][^\r\n]*)?\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    });

    internal static bool IsSource(string source) =>
        MediaSourceKindPolicy.MatchesSourceId(source, MediaSourceKindPolicy.KuwoIdFragments);

    internal static bool TryTrackId(string? input, out string id)
    {
        id = "";
        if (string.IsNullOrWhiteSpace(input) || input.Length > 2048) return false;
        var match = Link.Match(input.Trim());
        if (!match.Success) return false;
        id = match.Groups["id"].Value;
        return true;
    }

    internal static Task<LyricsResult?> FetchAsync(
        string? input, MediaSnapshot snapshot, CancellationToken cancellationToken) =>
        FetchAsync(Client, input, snapshot, cancellationToken);

    internal static async Task<LyricsResult?> FetchAsync(
        HttpClient client, string? input, MediaSnapshot snapshot, CancellationToken cancellationToken)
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
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes)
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
            return Parse(bytes.ToArray(), snapshot, id);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or ArgumentException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal static LyricsResult? Parse(ReadOnlyMemory<byte> bytes, MediaSnapshot snapshot, string id)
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
            !Same(Scalar(song, "songName"), snapshot.Title) || !Same(Scalar(song, "artist"), snapshot.Artist) ||
            !Number(song, "duration", out var duration) || duration <= 0 || Math.Abs(duration - snapshot.Duration) > 2)
            return null;

        var lrc = new StringBuilder();
        long last = -1;
        foreach (var row in lines.EnumerateArray())
        {
            if (!Number(row, "time", out var seconds) || seconds < 0 ||
                seconds > Math.Min(snapshot.Duration, 86400) ||
                Scalar(row, "lineLyric")?.Trim() is not { Length: > 0 and <= 1024 } line ||
                line.Any(char.IsControl) || line.StartsWith('['))
                continue;
            long stamp = (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
            if (stamp <= last) continue;
            last = stamp;
            lrc.Append(FormattableString.Invariant($"[{stamp / 60000:00}:{stamp / 1000 % 60:00}.{stamp % 1000:000}]{line}\n"));
        }
        var request = new LyricsRequest(snapshot.Title, snapshot.Artist, "", snapshot.Duration, null);
        var doc = LyricsTextParser.Parse(lrc.ToString(), request: request, durationSeconds: snapshot.Duration);
        return doc.Lines.Count >= 2 && doc.SyncType == LyricsSyncType.LineSynced
            ? new LyricsResult(SourceName, doc) { TimingKey = $"{SourceName}:{id}" }
            : null;
    }

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b) &&
        string.Equals(a.Trim().Normalize(NormalizationForm.FormKC), b.Trim().Normalize(NormalizationForm.FormKC),
            StringComparison.OrdinalIgnoreCase);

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
