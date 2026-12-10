using System.Text;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Lyrics;

internal static class KugouShareLyrics
{
    // A browser fragment is not sent to the server. Resolve it locally and make
    // no HTTP request to a user-supplied URL. Do not interpret playlist/short links.
    internal static bool TryGetHash(string? input, out string hash)
    {
        hash = "";
        if (string.IsNullOrWhiteSpace(input) || input.Length > 2048 || input.Contains('%') ||
            !Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 ||
            (uri.IdnHost != "www.kugou.com" && uri.IdnHost != "kugou.com") ||
            uri.AbsolutePath is not ("/song" or "/song/") ||
            (uri.Query.Length > 0 && uri.Fragment.Length > 0))
            return false;

        var parameters = uri.Fragment.Length > 0 ? uri.Fragment : uri.Query;
        if (parameters.Length < 2)
            return false;

        string? value = null;
        var albumSeen = false;
        foreach (var token in parameters[1..].Split('&'))
        {
            var pair = token.Split('=', 2);
            if (pair.Length != 2)
                return false;
            if (pair[0] == "hash" && value is null && pair[1].Length == 32 && pair[1].All(Uri.IsHexDigit))
                value = pair[1];
            else if (pair[0] == "album_id" && !albumSeen && pair[1].Length is > 0 and <= 20 &&
                     pair[1].All(char.IsAsciiDigit))
                albumSeen = true;
            else
                return false;
        }

        if (value is null)
            return false;
        hash = value.ToUpperInvariant();
        return true;
    }

    internal static bool IsKugouSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;
        var normalized = source.Replace('\\', '/').Split('/')[^1];
        return normalized.Equals("kugou", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("KuGou.exe", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("KuGouMusic.exe", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("kugoumusic", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("kgmusic", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("kgmusic.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool MatchesRecording(LyricsRequest request, string? title, string? artist, int durationMilliseconds)
    {
        return IsKugouSource(request.SourceAppId) &&
               request.DurationSeconds is double duration && double.IsFinite(duration) && duration > 0 &&
               durationMilliseconds > 0 && Math.Abs(duration * 1000 - durationMilliseconds) <= 2000 &&
               EqualText(title, request.Title) && EqualText(artist, request.Artist);
    }

    private static bool EqualText(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
        string.Equals(FormatText(left), FormatText(right), StringComparison.OrdinalIgnoreCase);

    private static string FormatText(string value) => System.Text.RegularExpressions.Regex.Replace(
        value.Trim().Normalize(NormalizationForm.FormKC), @"\s+(?=\()", "");
}
