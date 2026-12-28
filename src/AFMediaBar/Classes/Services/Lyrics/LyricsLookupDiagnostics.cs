using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services.Lyrics;

internal enum LyricsEmptyReason { None, Disabled, NoSource, Network, Timeout, Unavailable }

internal sealed class LyricsChoices(List<LyricsAlternative> items, LyricsEmptyReason reason)
    : ReadOnlyCollection<LyricsAlternative>(items)
{
    internal LyricsEmptyReason EmptyReason { get; } = reason;
}

// BUG-1383. Several adapters deliberately swallow failures to try another
// endpoint. Carry only a category across those calls, never the exception,
// URL, track or request. Parallel providers get separate execution contexts.
internal sealed class LyricsLookupDiagnostics
{
    private enum Outcome { Empty, Timeout, Dns, AccessDenied, Refused, Proxy, Tls, Connection, RateLimit, Http, Error }
    private static readonly AsyncLocal<LyricsLookupDiagnostics?> Active = new();
    private int _outcome;
    private Outcome Result => (Outcome)Volatile.Read(ref _outcome);

    internal Task<LyricsResult?> Start(ILyricsProvider provider, LyricsRequest request, CancellationToken token)
    {
        var previous = Active.Value;
        Active.Value = this;
        try { return provider.GetLyricsAsync(request, token); }
        finally { Active.Value = previous; }
    }

    internal static void Observe(Exception error) => Active.Value?.Record(error);
    internal static void ObserveTimeout() => Active.Value?.Remember(Outcome.Timeout);

    internal static void Observe(HttpStatusCode status)
    {
        if ((int)status >= 400) Active.Value?.Remember(FromStatus(status));
    }

    internal void Record(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
        {
            if (cause is SocketException socket)
            {
                Remember(socket.SocketErrorCode switch
                {
                    SocketError.HostNotFound or SocketError.TryAgain or SocketError.NoData => Outcome.Dns,
                    SocketError.AccessDenied => Outcome.AccessDenied,
                    SocketError.ConnectionRefused => Outcome.Refused,
                    SocketError.TimedOut => Outcome.Timeout,
                    _ => Outcome.Connection
                });
                return;
            }
        }
        Remember(error switch
        {
            TimeoutException or OperationCanceledException => Outcome.Timeout,
            HttpRequestException { StatusCode: { } status } => FromStatus(status),
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => Outcome.Dns,
            HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => Outcome.Proxy,
            HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => Outcome.Tls,
            HttpRequestException => Outcome.Connection,
            _ => Outcome.Error
        });
    }

    private static Outcome FromStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.NotFound => Outcome.Empty,
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => Outcome.Timeout,
        HttpStatusCode.ProxyAuthenticationRequired => Outcome.Proxy,
        HttpStatusCode.TooManyRequests => Outcome.RateLimit,
        _ => Outcome.Http
    };

    private void Remember(Outcome outcome) =>
        Interlocked.CompareExchange(ref _outcome, (int)outcome, (int)Outcome.Empty);

    // Publish once, only if local and online lookups both yielded no choices.
    // A source with an error does not mean every source failed.
    internal static LyricsEmptyReason Miss(bool manual, LyricsSourceSettings settings,
        IReadOnlyList<ILyricsProvider> providers, LyricsLookupDiagnostics[] attempts)
    {
        var reason = EmptyReason(settings, attempts);
        if (AppLogService.Current is { } log)
        {
            var fields = providers.Count == 0 ? reason.ToString() : string.Join(" ", providers
                .Select((p, i) => (p.SourceName, attempts[i].Result))
                .Where(entry => LyricsSourceCatalog.DefaultOrder.Contains(entry.SourceName))
                .Select(entry => $"{entry.SourceName}={entry.Result}"));
            if (fields.Length > 0)
                log.Info("LyricsLookup", (manual ? "manual " : "auto ") + fields);
        }
        return reason;
    }

    private static LyricsEmptyReason EmptyReason(LyricsSourceSettings settings, LyricsLookupDiagnostics[] attempts)
    {
        if (attempts.Length == 0)
            return settings.Normalize().EnabledSourceIds is { Count: 0 }
                ? LyricsEmptyReason.Disabled : LyricsEmptyReason.NoSource;
        if (attempts.Any(a => a.Result is Outcome.Dns or Outcome.AccessDenied or Outcome.Refused or
            Outcome.Proxy or Outcome.Tls or Outcome.Connection)) return LyricsEmptyReason.Network;
        if (attempts.Any(a => a.Result == Outcome.Timeout)) return LyricsEmptyReason.Timeout;
        return attempts.Any(a => a.Result != Outcome.Empty) ? LyricsEmptyReason.Unavailable : LyricsEmptyReason.None;
    }

    internal static bool IsSafeReport(string fields)
    {
        if (fields is "Disabled" or "NoSource") return true;
        var pairs = fields.Split(' ');
        if (pairs.Length > LyricsSourceCatalog.DefaultOrder.Count) return false;
        foreach (var pair in pairs)
        {
            int split = pair.IndexOf('=');
            if (split <= 0 || !LyricsSourceCatalog.DefaultOrder.Contains(pair[..split]) ||
                !Enum.IsDefined(typeof(Outcome), pair[(split + 1)..])) return false;
        }
        return true;
    }
}
