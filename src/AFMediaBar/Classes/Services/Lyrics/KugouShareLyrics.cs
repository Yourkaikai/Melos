using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services.Lyrics;

internal static class KugouShareLyrics
{
    private const int MaxRedirectHops = 4;
    private const int MaxPageBytes = 512 * 1024;
    private static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(6);

    private static readonly HashSet<string> ShortLinkHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "t1.kugou.com",
        "t2.kugou.com",
        "t3.kugou.com",
        "t4.kugou.com"
    };

    private static readonly HashSet<string> AllowedRedirectHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "www.kugou.com",
        "kugou.com",
        "m.kugou.com",
        "wwwapi.kugou.com",
        "t1.kugou.com",
        "t2.kugou.com",
        "t3.kugou.com",
        "t4.kugou.com"
    };

    private static readonly Regex HtmlHashRegex = new(
        @"(?:""(?:file_?|audio_?)?hash""\s*:\s*""|(?<![A-Za-z0-9_])hash=)(?<hash>[0-9a-fA-F]{32})(?![0-9a-fA-F])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    internal static bool IsSupportedShareInput(string? input) =>
        TryGetHash(input, out _) || TryGetShortLink(input, out _);

    // Direct song links resolve locally with zero HTTP requests. Short links are rejected here
    // and handled explicitly by TryGetShortLink / ResolveHashAsync.
    internal static bool TryGetHash(string? input, out string hash)
    {
        hash = "";
        foreach (var candidate in ShareLinkExtractor.ExtractHttpsCandidates(input))
        {
            if (TryGetHashFromDirectUrl(candidate, out hash))
                return true;
        }
        return false;
    }

    internal static bool TryGetShortLink(string? input, out Uri shortUrl)
    {
        shortUrl = null!;
        foreach (var candidate in ShareLinkExtractor.ExtractHttpsCandidates(input))
        {
            if (TryParseShortLinkUrl(candidate, out shortUrl))
                return true;
        }
        return false;
    }

    internal static async Task<string?> ResolveHashAsync(
        string? input, CancellationToken cancellationToken, HttpClient? client = null)
    {
        if (TryGetHash(input, out var directHash))
            return directHash;
        if (!TryGetShortLink(input, out var currentUrl))
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        var http = client ?? LyricsHttpClients.SharePage;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(ResolveTimeout);

        for (int hop = 0; hop < MaxRedirectHops; hop++)
        {
            if (TryExtractHashFromSingleSongUri(currentUrl, out var immediateHash))
                return immediateHash;

            using var response = await http.GetAsync(
                currentUrl, HttpCompletionOption.ResponseHeadersRead, budget.Token).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                var location = response.Headers.Location;
                if (location is null || !Uri.TryCreate(currentUrl, location, out var resolved) ||
                    !TryNormalizeAllowedRedirectTarget(resolved, out var nextUrl))
                    return null;

                if (TryExtractHashFromSingleSongUri(nextUrl, out var redirectedHash))
                    return redirectedHash;

                currentUrl = nextUrl;
                continue;
            }

            if (!LyricsHttpClients.IsSuccessfulShareResponse(response) || IsDisallowedCollectionPath(currentUrl.AbsolutePath) ||
                response.Content.Headers.ContentLength > MaxPageBytes)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(budget.Token).ConfigureAwait(false);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer, budget.Token).ConfigureAwait(false)) > 0)
            {
                if (output.Length + read > MaxPageBytes)
                    return null;
                output.Write(buffer, 0, read);
            }

            budget.Token.ThrowIfCancellationRequested();
            return TryExtractUniqueHashFromHtml(Encoding.UTF8.GetString(output.ToArray()), out var pageHash)
                ? pageHash
                : null;
        }

        return null;
    }

    internal static bool IsKugouSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return false;
        // A branded app ID can contain the player name. Do not infer identity from an unrelated executable suffix.
        if (source.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !source.Contains('!') &&
            System.IO.Path.GetFileNameWithoutExtension(source).ToLowerInvariant() is not ("kugou" or "kugoumusic" or "kgmusic"))
            return false;
        return KugouClientControls.IsSource(source);
    }

    internal static bool MatchesRecording(LyricsRequest request, string? title, string? artist, int durationMilliseconds)
    {
        return IsKugouSource(request.SourceAppId) &&
               request.DurationSeconds is double duration && double.IsFinite(duration) && duration > 0 &&
               durationMilliseconds > 0 && Math.Abs(duration * 1000 - durationMilliseconds) <= 2000 &&
               EqualText(title, request.Title) && ArtistsMatch(artist, request);
    }

    private static bool ArtistsMatch(string? actual, LyricsRequest request)
    {
        if (EqualText(actual, request.Artist)) return true;
        var separators = request.ArtistSeparators ?? AFMediaBar.Classes.Settings.ArtistSeparatorSettings.Default.Separators;
        return QQMusicDesktopCatalog.MatchArtists(ArtistSeparatorPolicy.Split(request.Artist, separators),
            ArtistSeparatorPolicy.Split(actual, separators), EqualText);
    }

    private static bool TryGetHashFromDirectUrl(string input, out string hash)
    {
        hash = "";
        if (string.IsNullOrWhiteSpace(input) || input.Length > ShareLinkExtractor.MaxUrlLength ||
            !Uri.TryCreate(input.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            uri.UserInfo.Length != 0 ||
            (uri.IdnHost != "www.kugou.com" && uri.IdnHost != "kugou.com") ||
            uri.AbsolutePath is not ("/song" or "/song/"))
            return false;

        // Uri normalizes escaped unreserved characters, including a forged "%68ash" key.
        // Percent encoding is meaningful only in parameter values of this endpoint.
        if (input.Split('?', '#', '&').Any(part => part.Split('=', 2)[0].Contains('%'))) return false;
        string? value = null;
        var albumSeen = false;
        foreach (var parameters in new[] { uri.Query, uri.Fragment })
        foreach (var token in parameters.TrimStart('?', '#').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = token.Split('=', 2);
            if (pair[0].Length == 0 || pair[0].Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-')))
                return false;
            if (pair.Length != 2)
            {
                if (parameters == uri.Fragment && !pair[0].Equals("hash", StringComparison.OrdinalIgnoreCase)) continue;
                return false;
            }
            if (pair[0] == "hash" && value is null && pair[1].Length == 32 && pair[1].All(Uri.IsHexDigit))
                value = pair[1];
            else if (pair[0] == "album_id" && !albumSeen && pair[1].Length is > 0 and <= 20 &&
                     pair[1].All(char.IsAsciiDigit))
                albumSeen = true;
            else if (pair[0].Equals("hash", StringComparison.OrdinalIgnoreCase) ||
                     pair[0].Equals("album_id", StringComparison.OrdinalIgnoreCase) ||
                     Uri.UnescapeDataString(pair[1]).Any(c => char.IsControl(c) || c is ':' or '/' or '\\' or '?' or '#' or '@' or '&'))
                return false;
        }

        if (value is null)
            return false;
        hash = value.ToUpperInvariant();
        return true;
    }

    private static bool TryParseShortLinkUrl(string raw, out Uri url)
    {
        url = null!;
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > ShareLinkExtractor.MaxUrlLength ||
            raw.Contains("..", StringComparison.Ordinal) ||
            !Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
            return false;

        var host = uri.IdnHost;
        var path = uri.AbsolutePath;
        if (IsDisallowedCollectionPath(path))
            return false;

        if (ShortLinkHosts.Contains(host))
        {
            if (path.Equals("/song.html", StringComparison.OrdinalIgnoreCase))
            {
                if (HasSafeQueryValue(uri.Query, "id"))
                {
                    url = uri;
                    return true;
                }
                return false;
            }

            var token = path.Trim('/');
            if (token.Length is >= 4 and <= 40 && !token.Contains('/') &&
                token.All(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'))
            {
                url = new Uri($"https://{host}/{token}");
                return true;
            }
            return false;
        }

        if (host.Equals("m.kugou.com", StringComparison.OrdinalIgnoreCase))
        {
            if (path.Equals("/share/song.html", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("/kgsong/", StringComparison.OrdinalIgnoreCase))
            {
                url = uri;
                return true;
            }
        }

        if ((host.Equals("www.kugou.com", StringComparison.OrdinalIgnoreCase) ||
             host.Equals("kugou.com", StringComparison.OrdinalIgnoreCase)) &&
            path.StartsWith("/mixsong/", StringComparison.OrdinalIgnoreCase) &&
            path.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            url = uri;
            return true;
        }

        return false;
    }

    private static bool TryNormalizeAllowedRedirectTarget(Uri resolved, out Uri normalized)
    {
        normalized = null!;
        if (resolved.Scheme is not ("https" or "http") || !resolved.IsDefaultPort || resolved.UserInfo.Length != 0)
            return false;
        if (!AllowedRedirectHosts.Contains(resolved.IdnHost) || IsDisallowedCollectionPath(resolved.AbsolutePath))
            return false;

        // Kugou short-link servers often respond with an http:// Location on kugou.com hosts.
        // Always upgrade allowlisted hosts to HTTPS rather than sending cleartext traffic.
        if (resolved.Scheme == Uri.UriSchemeHttp)
        {
            var builder = new UriBuilder(resolved)
            {
                Scheme = Uri.UriSchemeHttps,
                Port = -1
            };
            normalized = builder.Uri;
        }
        else
        {
            normalized = resolved;
        }

        return true;
    }

    private static bool TryExtractHashFromSingleSongUri(Uri uri, out string hash)
    {
        hash = "";
        if (IsDisallowedCollectionPath(uri.AbsolutePath))
            return false;
        if (TryGetHashFromDirectUrl(uri.AbsoluteUri, out hash))
            return true;

        var isSongRoute = uri.AbsolutePath.Equals("/song", StringComparison.OrdinalIgnoreCase) ||
                          uri.AbsolutePath.Equals("/song/", StringComparison.OrdinalIgnoreCase) ||
                          uri.AbsolutePath.Equals("/share/song.html", StringComparison.OrdinalIgnoreCase) ||
                          uri.AbsolutePath.StartsWith("/kgsong/", StringComparison.OrdinalIgnoreCase) ||
                          uri.AbsolutePath.StartsWith("/mixsong/", StringComparison.OrdinalIgnoreCase);
        if (!isSongRoute)
            return false;

        return TryFindHashParam(uri.Fragment, out hash) || TryFindHashParam(uri.Query, out hash);
    }

    private static bool TryFindHashParam(string parameters, out string hash)
    {
        hash = "";
        if (string.IsNullOrWhiteSpace(parameters) || parameters.Length < 2)
            return false;

        string? found = null;
        foreach (var token in parameters[1..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = token.Split('=', 2);
            if (pair.Length != 2 || !pair[0].Equals("hash", StringComparison.OrdinalIgnoreCase))
                continue;

            var value = pair[1].Trim();
            if (value.Length != 32 || !value.All(Uri.IsHexDigit))
                return false;

            var upper = value.ToUpperInvariant();
            if (found is not null && !string.Equals(found, upper, StringComparison.Ordinal))
                return false;
            found = upper;
        }

        if (found is null)
            return false;
        hash = found;
        return true;
    }

    private static bool TryExtractUniqueHashFromHtml(string html, out string hash)
    {
        hash = "";
        if (string.IsNullOrWhiteSpace(html))
            return false;

        string? unique = null;
        foreach (Match match in HtmlHashRegex.Matches(html))
        {
            var candidate = match.Groups["hash"].Value.ToUpperInvariant();
            if (unique is null)
            {
                unique = candidate;
            }
            else if (!string.Equals(unique, candidate, StringComparison.Ordinal))
            {
                // Refuse to guess when a page embeds multiple different song hashes (e.g. playlists).
                return false;
            }
        }

        if (unique is null)
            return false;
        hash = unique;
        return true;
    }

    private static bool HasSafeQueryValue(string query, string key)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length < 2)
            return false;
        foreach (var token in query[1..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = token.Split('=', 2);
            if (pair.Length == 2 && pair[0].Equals(key, StringComparison.OrdinalIgnoreCase) &&
                pair[1].Length is >= 2 and <= 64 &&
                pair[1].All(static ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'))
                return true;
        }
        return false;
    }

    private static bool IsDisallowedCollectionPath(string path) =>
        path.Contains("/songlist", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/zlist", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/playlist", StringComparison.OrdinalIgnoreCase);

    private static bool EqualText(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
        string.Equals(FormatText(left), FormatText(right), StringComparison.OrdinalIgnoreCase);

    private static string FormatText(string value) => Regex.Replace(
        value.Trim().Normalize(NormalizationForm.FormKC).Replace(", ", ","), @"\s+(?=\()", "");
}
