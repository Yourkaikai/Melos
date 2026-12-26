using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal static class LxMusicFavorite
{
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        BaseAddress = new Uri(LxMusicMediaProvider.DefaultBaseUrl),
        Timeout = TimeSpan.FromSeconds(2)
    };

    internal static bool Supports(MediaSnapshot track) => track.IsConnected &&
        !string.IsNullOrWhiteSpace(track.Title) &&
        MediaSourceKindPolicy.MatchesSourceId(track.SourceId, MediaSourceKindPolicy.LxMusicIdFragments);

    internal static async Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token)
    {
        if (!Supports(track)) return null;
        try
        {
            var current = await ReadAsync(track, token).ConfigureAwait(false);
            if (current is null || target is null || current == target) return current;

            using var write = await Http.GetAsync(target.Value ? "/collect" : "/uncollect", token).ConfigureAwait(false);
            if (!write.IsSuccessStatusCode) return null;
            for (var i = 0; i < 10; i++)
            {
                await Task.Delay(150, token).ConfigureAwait(false);
                current = await ReadAsync(track, token).ConfigureAwait(false);
                if (current is null || current == target) return current;
            }
        }
        catch (HttpRequestException) { }
        catch (JsonException) { }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        return null;
    }

    private static async Task<bool?> ReadAsync(MediaSnapshot track, CancellationToken token)
    {
        var json = await Http.GetStringAsync("/status?filter=status,name,singer,duration,collect", token).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        return ParseFavorite(track, doc.RootElement);
    }

    internal static bool? ParseFavorite(MediaSnapshot track, JsonElement root)
    {
        static bool MatchingDuration(JsonElement duration, double expected)
        {
            double seconds;
            if (duration.ValueKind == JsonValueKind.Number)
            {
                if (!duration.TryGetDouble(out seconds)) return false;
            }
            else if (duration.ValueKind != JsonValueKind.String ||
                !double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) return false;
            return double.IsFinite(seconds) && Math.Abs(seconds - expected) <= 1;
        }

        if (root.ValueKind != JsonValueKind.Object || ReadText("status") is not ("playing" or "paused") ||
            ReadText("name") != track.Title.Trim() || (ReadText("singer") ?? "") != track.Artist.Trim() ||
            (track.Duration > 0 && (!root.TryGetProperty("duration", out var duration) ||
             !MatchingDuration(duration, track.Duration))) || !root.TryGetProperty("collect", out var collect)) return null;
        return collect.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

        string? ReadText(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() : null;
    }
}
