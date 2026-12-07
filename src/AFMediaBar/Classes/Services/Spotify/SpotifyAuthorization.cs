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

    internal static async Task<(string Code, string Verifier)> AuthorizeAsync(string clientId, CancellationToken cancellation,
        Func<string, bool>? openBrowser = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var state = Base64Url(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(48));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var uri = new Uri(RedirectUri);
        using var listener = new TcpListener(IPAddress.Loopback, uri.Port);
        listener.ExclusiveAddressUse = true;
        listener.Start();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var url = "https://accounts.spotify.com/authorize?response_type=code&code_challenge_method=S256&show_dialog=true" +
                  $"&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(RedirectUri)}" +
                  $"&scope={Uri.EscapeDataString(Scope)}&state={state}&code_challenge={challenge}";
        if (!(openBrowser ?? ExternalLinkLauncher.TryOpen)(url))
            throw new InvalidOperationException("Browser unavailable");

        while (true)
        {
            using var socket = await listener.AcceptTcpClientAsync(timeout.Token).ConfigureAwait(false);
            using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            readTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var stream = socket.GetStream();
            Uri? callback;
            try { callback = await ReadRequestAsync(stream, readTimeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (readTimeout.IsCancellationRequested && !timeout.IsCancellationRequested) { continue; }
            catch (IOException) { continue; }

            var query = HttpUtility.ParseQueryString(callback?.Query ?? "");
            bool valid = callback?.AbsolutePath == uri.AbsolutePath && query["state"] == state &&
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
            catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
            timeout.Token.ThrowIfCancellationRequested();
            if (callbackError == "access_denied") throw new OperationCanceledException("Spotify access declined");
            if (callbackError is not null) throw new InvalidOperationException("Spotify authorization failed");
            if (!string.IsNullOrWhiteSpace(code)) return (code, verifier);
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
            length += read;
            string header = Encoding.ASCII.GetString(bytes, 0, length);
            if (!header.Contains("\r\n\r\n", StringComparison.Ordinal)) continue;
            var line = header[..header.IndexOf("\r\n", StringComparison.Ordinal)].Split(' ');
            if (line.Length != 3 || line[0] != "GET" || !line[1].StartsWith("/spotify/callback?", StringComparison.Ordinal))
                return null;
            return Uri.TryCreate(new Uri(RedirectUri), line[1], out var result) ? result : null;
        }
        return null;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
