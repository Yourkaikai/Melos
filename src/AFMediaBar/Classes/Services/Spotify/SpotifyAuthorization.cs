using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

internal static class SpotifyAuthorization
{
    internal const string RedirectUri = "http://127.0.0.1:43821/spotify/callback";
    internal const string Scope = "user-read-playback-state user-modify-playback-state user-library-read user-library-modify";

    internal static bool IsClientId(string? value) => value?.Length == 32 && value.All(char.IsAsciiHexDigit);
    internal static string? BundledClientId { get; } = ReadBundledClientId();

    private static string? ReadBundledClientId()
    {
        string? id = typeof(SpotifyAuthorization).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "SpotifyClientId")?.Value;
        return IsClientId(id) ? id : null;
    }

    internal static readonly TimeSpan DefaultAuthorizeTimeout = TimeSpan.FromMinutes(3);

    internal static async Task<(string Code, string Verifier)> AuthorizeAsync(string clientId, CancellationToken cancellation,
        Func<string, bool>? openBrowser = null, TimeSpan? authorizeTimeout = null)
    {
        if (cancellation.IsCancellationRequested)
            throw new SpotifyAuthCanceledException(SpotifyAuthStage.Authorize, "Spotify authorization canceled");
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var uri = new Uri(RedirectUri);
        using var listener = new TcpListener(IPAddress.Loopback, uri.Port);
        listener.ExclusiveAddressUse = true;
        listener.Start();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(authorizeTimeout ?? DefaultAuthorizeTimeout);
        var url = "https://accounts.spotify.com/authorize?response_type=code&code_challenge_method=S256&show_dialog=true" +
                  $"&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
                  $"&scope={Uri.EscapeDataString(Scope)}&state={state}&code_challenge={challenge}";
        if (!(openBrowser ?? ExternalLinkLauncher.TryOpen)(url))
            throw new SpotifyAuthException(SpotifyAuthStage.Authorize, SpotifyAuthFailureKind.BrowserUnavailable, "Browser unavailable");

        // Chromium may preconnect and leave a socket idle before redirecting.
        // Keep a bounded number of independent readers and drain them on exit.
        var readers = Enumerable.Range(0, 4).Select(_ => AcceptCallbackAsync(listener, uri, state, timeout.Token)).ToArray();
        try
        {
            var first = await Task.WhenAny(readers).ConfigureAwait(false);
            return (await first.ConfigureAwait(false), verifier);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new SpotifyAuthException(SpotifyAuthStage.Authorize, SpotifyAuthFailureKind.Timeout,
                "Spotify authorization timed out", innerException: ex);
        }
        catch (OperationCanceledException ex) when (cancellation.IsCancellationRequested)
        {
            throw new SpotifyAuthCanceledException(SpotifyAuthStage.Authorize, "Spotify authorization canceled", ex);
        }
        finally
        {
            timeout.Cancel();
            // The winning reader's success or error has already been observed.
            await ((Task)Task.WhenAll(readers)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private static async Task<string> AcceptCallbackAsync(TcpListener listener, Uri uri, string state, CancellationToken cancellation)
    {
        var expected = Encoding.ASCII.GetBytes(state);
        while (true)
        {
            using var socket = await listener.AcceptTcpClientAsync(cancellation).ConfigureAwait(false);
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            readTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var stream = socket.GetStream();
            Uri? callback;
            try { callback = await ReadRequestAsync(stream, readTimeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (readTimeout.IsCancellationRequested && !cancellation.IsCancellationRequested) { continue; }
            catch (IOException) { continue; }

            var query = HttpUtility.ParseQueryString(callback?.Query ?? "");
            bool valid = callback?.AbsolutePath == uri.AbsolutePath && query["state"] is { } supplied &&
                CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(supplied), expected) &&
                (!string.IsNullOrWhiteSpace(query["code"]) || !string.IsNullOrWhiteSpace(query["error"]));
            var callbackError = valid ? query["error"] : null;
            string? code = valid && callbackError is null ? query["code"] : null;
            var status = valid ? "200 OK" : "400 Bad Request";
            var message = !valid ? "Invalid Spotify callback." : callbackError is null ?
                "Return to Melos to finish connecting Spotify." : "Spotify was not connected. Return to Melos.";
            var reply = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: {message.Length}\r\n\r\n{message}");
            // The browser can close the tab after sending its callback. Its reply is
            // informational; losing that socket must not discard a code or denial.
            try { await stream.WriteAsync(reply, readTimeout.Token).ConfigureAwait(false); }
            catch (IOException) { }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
            cancellation.ThrowIfCancellationRequested();
            if (callbackError == "access_denied")
                throw new SpotifyAuthException(SpotifyAuthStage.Authorize, SpotifyAuthFailureKind.AccessDenied, "Spotify access declined");
            if (callbackError is not null)
                throw new SpotifyAuthException(SpotifyAuthStage.Authorize, SpotifyAuthFailureKind.HttpError,
                    "Spotify authorization failed", oauthError: SpotifyAuthDiagnostics.SanitizeOAuthError(callbackError));
            if (!string.IsNullOrWhiteSpace(code)) return code;
        }
    }

    private static async Task<Uri?> ReadRequestAsync(NetworkStream stream, CancellationToken cancellation)
    {
        // The browser may split the request across packets. Bound both the header size and read time.
        var bytes = new byte[8192];
        int length = 0;
        while (length < bytes.Length)
        {
            int read = await stream.ReadAsync(bytes.AsMemory(length), cancellation).ConfigureAwait(false);
            if (read == 0) return null;
            int start = Math.Max(0, length - 3);
            length += read;
            if (bytes.AsSpan(start, length - start).IndexOf("\r\n\r\n"u8) < 0) continue;
            int lineEnd = bytes.AsSpan(0, length).IndexOf("\r\n"u8);
            var line = Encoding.ASCII.GetString(bytes, 0, lineEnd).Split(' ');
            if (line.Length != 3 || line[0] != "GET" || !line[1].StartsWith("/spotify/callback?", StringComparison.Ordinal))
                return null;
            return Uri.TryCreate(new Uri(RedirectUri), line[1], out var result) ? result : null;
        }
        return null;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
