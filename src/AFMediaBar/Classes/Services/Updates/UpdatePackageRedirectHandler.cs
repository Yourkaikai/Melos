using System.Net.Http;

namespace AFMediaBar.Classes.Services.Updates;

// Installer responses can point to signed object-storage URLs. Only follow
// bounded HTTPS redirects, with no credentials, cookies or arbitrary headers.
internal sealed class UpdatePackageRedirectHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    internal static bool CanRedirect(Uri origin, Uri target)
    {
        if (target.Scheme != Uri.UriSchemeHttps || target.UserInfo.Length != 0 || target.IsLoopback ||
            target.HostNameType != UriHostNameType.Dns) return false;
        string host = target.IdnHost.TrimEnd('.');
        if (!host.Contains('.') || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".lan", StringComparison.OrdinalIgnoreCase)) return false;
        string source = origin.IdnHost.TrimEnd('.');
        if (source.Equals(host, StringComparison.OrdinalIgnoreCase))
            return target.Port == origin.Port;
        if (!target.IsDefaultPort) return false;
        // CNB uses rotating signed asset hosts. Third-party accelerators may
        // return to GitHub's release hosts, never to an arbitrary new origin.
        if (source.Equals("cnb.cool", StringComparison.OrdinalIgnoreCase))
        {
            var parts = host.Split('.');
            return host.EndsWith(".cnb.cool", StringComparison.OrdinalIgnoreCase) ||
                (parts.Length >= 5 && parts[^4].Equals("cos", StringComparison.OrdinalIgnoreCase) &&
                 host.EndsWith(".myqcloud.com", StringComparison.OrdinalIgnoreCase));
        }
        return (source.Contains('.') && host.EndsWith("." + source, StringComparison.OrdinalIgnoreCase)) ||
            host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var origin = request.RequestUri!;
        var current = origin;
        var response = await base.SendAsync(request, token).ConfigureAwait(false);
        for (int redirects = 0; redirects < 5 && (int)response.StatusCode is 301 or 302 or 303 or 307 or 308; redirects++)
        {
            if (request.Method != HttpMethod.Get || response.Headers.Location is not { } location ||
                !Uri.TryCreate(current, location, out var next) || !CanRedirect(origin, next)) return response;
            response.Dispose();
            using var follow = new HttpRequestMessage(HttpMethod.Get, next);
            follow.Headers.Range = request.Headers.Range;
            follow.Headers.IfRange = request.Headers.IfRange;
            response = await base.SendAsync(follow, token).ConfigureAwait(false);
            current = next;
        }
        return response;
    }
}
