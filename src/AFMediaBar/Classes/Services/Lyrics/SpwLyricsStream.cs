using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Lyrics;

internal static class SpwLyricsStream
{
    // v1/events immediately includes the same complete snapshot as v1/current.
    // No preliminary probe, cookies, redirects, proxy or identifying query string.
    internal static async Task FollowAsync(SpwLyricsSettings settings, LyricsRequest track,
        Func<SpwFrame?, SpwStatusKind, Task> report, CancellationToken stop)
    {
        if (!settings.Normalize().Enabled || !SpwLyricsSubscription.IsSalt(track.SourceAppId)) return;
        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false, UseCookies = false, AllowAutoRedirect = false, ActivityHeadersPropagator = null,
            ConnectTimeout = TimeSpan.FromSeconds(1), MaxResponseHeadersLength = 16
        });
        var endpoint = new Uri(FormattableString.Invariant($"http://127.0.0.1:{settings.Port}/v1/events"));
        var retry = TimeSpan.FromSeconds(3);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                if (settings.ReadToken() is not { } token)
                {
                    await report(null, SpwStatusKind.Denied);
                    return;
                }
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.Accept.Add(new("text/event-stream"));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromMilliseconds(1500));
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ||
                    (int)response.StatusCode is >= 300 and < 400)
                {
                    await report(null, SpwStatusKind.Denied);
                    return;
                }
                if (response.StatusCode == HttpStatusCode.OK && string.Equals(
                    response.Content.Headers.ContentType?.MediaType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
                {
                    await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
                    using var stream = new BoundedEvents(input, timeout);
                    var protocol = new SpwLyricsProtocol(track);
                    var events = SseParser.Create(stream);
                    await foreach (var item in events.EnumerateAsync(timeout.Token))
                    {
                        stop.ThrowIfCancellationRequested();
                        retry = TimeSpan.FromMilliseconds(Math.Clamp(events.ReconnectionInterval.TotalMilliseconds, 3000, 60000));
                        if (!protocol.Apply(item.EventType, item.Data, item.EventId)) continue;
                        timeout.Token.ThrowIfCancellationRequested();
                        stream.SawSnapshot();
                        await report(protocol.Current, protocol.Current is null ? SpwStatusKind.NoMatch : SpwStatusKind.Active);
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Never log a response, request header or parser exception containing local data.
            }
            if (stop.IsCancellationRequested) return;
            await report(null, SpwStatusKind.Unavailable);
            await Task.Delay(retry, stop);
        }
    }

    // Bound the raw event before the framework parser allocates a whole line.
    // Heartbeat comments are deliberately invisible to SseParser's consumer.
    private sealed class BoundedEvents(Stream input, CancellationTokenSource timeout) : Stream
    {
        private int _bytes;
        private bool _hasData, _cr, _live;

        internal void SawSnapshot()
        {
            _live = true;
            timeout.CancelAfter(TimeSpan.FromSeconds(40));
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = await input.ReadAsync(buffer, cancellationToken);
            foreach (byte value in buffer.Span[..count])
            {
                if (++_bytes > 4 * 1024 * 1024) throw new InvalidDataException();
                if (value == '\n' && _cr) { _cr = false; continue; }
                _cr = value == '\r';
                if (_cr || value == '\n')
                {
                    if (!_hasData) _bytes = 0;
                    _hasData = false;
                }
                else _hasData = true;
            }
            if (_live && count > 0) timeout.CancelAfter(TimeSpan.FromSeconds(40));
            return count;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Flush() { }
    }
}
