using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

internal static class LxMusicFavorite
{
    private static readonly HttpClient Http = new(new HttpClientHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false })
    {
        BaseAddress = new Uri(LxMusicMediaProvider.DefaultBaseUrl),
        MaxResponseContentBufferSize = 1 * 1024 * 1024, Timeout = TimeSpan.FromMilliseconds(900)
    };

    internal static bool Supports(MediaSnapshot track) => track.IsConnected &&
        !string.IsNullOrWhiteSpace(track.Title) &&
        MediaSourceKindPolicy.MatchesSourceId(track.SourceId, MediaSourceKindPolicy.LxMusicIdFragments);

    private static readonly Client Local = new(Http, LxMusicMediaProvider.IsProcessRunning, TimeProvider.System);

    internal static Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token) =>
        Local.ApplyAsync(track, target, token);

    internal sealed class Client(HttpClient http, Func<bool> running, TimeProvider clock)
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private long? _statusFailedAt;

        internal async Task<bool?> ApplyAsync(MediaSnapshot track, bool? target, CancellationToken token)
        {
            if (!Supports(track)) return null;
            // Background hover/poll reads should never queue behind a pending write.
            if (!await _gate.WaitAsync(target is null ? 0 : Timeout.Infinite, token).ConfigureAwait(false)) return null;
            try
            {
                if (target is null && _statusFailedAt is { } failure && clock.GetElapsedTime(failure) < TimeSpan.FromSeconds(10)) return null;
                if (!await Task.Run(running, token).ConfigureAwait(false)) return null;
                var current = await ReadAsync(track, token).ConfigureAwait(false);
                if (current is null || target is null || current == target) return current;

                using var write = await http.GetAsync(target.Value ? "/collect" : "/uncollect", token).ConfigureAwait(false);
                write.EnsureSuccessStatusCode();
                for (var i = 0; i < 10; i++)
                {
                    await Task.Delay(150, token).ConfigureAwait(false);
                    current = await ReadAsync(track, token).ConfigureAwait(false);
                    if (current is null || current == target) return current;
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or JsonException or IOException or OperationCanceledException or InvalidOperationException)
            {
                // A rejected write does not invalidate a healthy status endpoint. Never replay it here.
                return null;
            }
            finally { _gate.Release(); }
            return null;
        }

        private async Task<bool?> ReadAsync(MediaSnapshot track, CancellationToken token)
        {
            try
            {
                var json = await http.GetStringAsync("/status?filter=status,name,singer,duration,collect", token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                _statusFailedAt = null;
                return ParseFavorite(track, doc.RootElement);
            }
            catch (Exception ex) when (!token.IsCancellationRequested &&
                ex is HttpRequestException or JsonException or IOException or OperationCanceledException or InvalidOperationException)
            {
                _statusFailedAt = clock.GetTimestamp();
                return null;
            }
        }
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

        if (root.ValueKind != JsonValueKind.Object) return null;
        var status = ReadText("status");
        if (!(string.Equals(status, "playing", StringComparison.OrdinalIgnoreCase) ||
              string.Equals(status, "paused", StringComparison.OrdinalIgnoreCase)) ||
            !string.Equals(ReadText("name"), track.Title.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(ReadText("singer") ?? "", track.Artist.Trim(), StringComparison.OrdinalIgnoreCase) ||
            (track.Duration > 0 && (!root.TryGetProperty("duration", out var duration) ||
             !MatchingDuration(duration, track.Duration))) || !root.TryGetProperty("collect", out var collect)) return null;
        return collect.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

        string? ReadText(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() : null;
    }
}
