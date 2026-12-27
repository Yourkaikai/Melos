using System;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using AFMediaBar.Classes.Services.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 更新清单端点解析：主地址与一方 GitHub Pages 回退地址顺序，以及环境变量覆盖行为。
/// Update manifest endpoint resolution: primary and first-party GitHub Pages fallback ordering plus environment override.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class UpdateManifestClientTests
{
    /// <summary>Only first-party endpoints may provide the expected installer digest.</summary>
    [TestMethod]
    public void ResolveEndpoints_IncludesFirstPartyGitHubPagesFallback()
    {
        var previous = Environment.GetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable);
        try
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, null);
            var endpoints = UpdateManifestClient.ResolveEndpoints();

            Assert.AreEqual(4, endpoints.Count);
            Assert.AreEqual("https://cnb.cool/Yourkaikai/Melos/-/git/raw/melos-updates/latest.json", endpoints[3]);
            Assert.AreEqual("https://api.github.com/repos/Yourkaikai/Melos/contents/docs/latest.json?ref=main", endpoints[0]);
            Assert.AreEqual("https://raw.githubusercontent.com/Yourkaikai/Melos/main/docs/latest.json", endpoints[2]);
            Assert.AreEqual("https://yourkaikai.github.io/Melos/latest.json", endpoints[1]);
            foreach (var endpoint in endpoints)
            {
                Assert.IsTrue(Uri.TryCreate(endpoint, UriKind.Absolute, out var uri));
                Assert.AreEqual(Uri.UriSchemeHttps, uri.Scheme);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, previous);
        }
    }

    [TestMethod]
    public async Task RateLimitedRepositoryApiUsesTheNewerValidFallback()
    {
        using var client = new HttpClient(new FallbackResponses());
        var result = await new UpdateManifestClient(client).FetchAsync("Melos/1.1.1", default);

        Assert.AreEqual("1.1.3", result.Manifest?.Version);
        Assert.AreEqual("raw.githubusercontent.com", new Uri(result.Endpoint!).Host);
    }

    [TestMethod]
    [DataRow("api.github.com", "charset")]
    [DataRow("yourkaikai.github.io", "charset")]
    [DataRow("yourkaikai.github.io", "timeout")]
    [DataRow("api.github.com", "brokenText")]
    public async Task Bug613_BadResponseDoesNotHideAWorkingRelease(string brokenHost, string failure)
    {
        using var client = new HttpClient(new ManifestResponses(host =>
        {
            if (host == brokenHost)
            {
                if (failure == "timeout") throw new OperationCanceledException();
                if (failure == "brokenText")
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("{\"product\":\"melos\",\"version\":\"3.1\",\"title\":\"\\uD83C\"}")
                    };
                var error = new StringContent("Connection unavailable");
                error.Headers.ContentType!.CharSet = "unknown-gateway-encoding";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = error };
            }
            return host == "raw.githubusercontent.com"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"product\":\"melos\",\"version\":\"3.1\"}") }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }));
        var result = await new UpdateManifestClient(client).FetchAsync("Melos/2.0.13", default);
        Assert.AreEqual("3.1", result.Manifest?.Version);
        Assert.AreEqual("raw.githubusercontent.com", new Uri(result.Endpoint!).Host);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
            new UpdateManifestClient(client).FetchAsync("Melos/2.0.13", cancelled.Token));
    }

    [TestMethod]
    public async Task Bug613_CleartextRemoteOverrideCannotProvideARelease()
    {
        var calls = 0;
        using var client = new HttpClient(new ManifestResponses(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var result = await new UpdateManifestClient(() => "http://updates.example/latest.json", client).FetchAsync("Melos/2.0.13", default);
        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(0, calls);
    }

    private sealed class ManifestResponses(Func<string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request.RequestUri!.Host));
    }

    [TestMethod]
    [DataRow("small")]
    [DataRow("redirect")]
    [DataRow("oversized")]
    public async Task Bug613_ProductionTransportReadsOnlyABoundedDirectManifest(string responseKind)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/latest.json";
        var check = new UpdateManifestClient(() => url).FetchAsync("Melos/2.0.13", stop.Token);
        using var socket = await listener.AcceptTcpClientAsync(stop.Token);
        using var stream = socket.GetStream();
        using var reader = new StreamReader(stream);
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
        var body = "{\"product\":\"melos\",\"version\":\"3.1\"}";
        if (responseKind == "oversized") body = body.PadRight(256 * 1024 + 1);
        if (responseKind == "redirect") body = string.Empty;
        var response = responseKind == "redirect"
            ? "HTTP/1.1 302 Found\r\nLocation: /other\r\nContent-Length: 0\r\n"
            : "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n";
        // No declared size on the 200 response. The bound must apply as bytes arrive.
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response + "Connection: close\r\n\r\n" + body), stop.Token);
        socket.Client.Shutdown(SocketShutdown.Send);
        listener.Stop();
        var result = await check;
        Assert.AreEqual(responseKind == "small", result.Succeeded);
        if (responseKind == "redirect") StringAssert.Contains(result.FailureReason, "302");
    }

    [TestMethod]
    [DataRow("ok", true)]
    [DataRow("redirect", false)]
    [DataRow("missing", false)]
    [DataRow("otherHost", false)]
    [DataRow("hashMismatch", false)]
    [DataRow("mandatory", false)]
    [DataRow("invalid", false)]
    public async Task Bug690_OnlyACompleteProjectMirrorCanSupplyAnUpdateAfterAllGitHubChecksFail(string scenario, bool expected)
    {
        int attempted = 0;
        const string path = "/download/V2.0.18/Melos-Setup-V2.0.18.exe";
        var digest = new string('a', 64);
        using var http = new HttpClient(new ManifestResponses(host =>
        {
            if (host != "cnb.cool")
            {
                Interlocked.Increment(ref attempted);
                throw new TaskCanceledException("network timeout");
            }
            Assert.AreEqual(3, attempted);
            if (scenario == "redirect") return new HttpResponseMessage(HttpStatusCode.Redirect);
            if (scenario == "missing") return new HttpResponseMessage(HttpStatusCode.NotFound);
            var text = System.Text.Json.JsonSerializer.Serialize(new
            {
                schemaVersion = 1, product = "melos", version = "2.0.18", mandatory = scenario == "mandatory",
                releasePageUrl = "https://github.com/Yourkaikai/Melos/releases/tag/V2.0.18",
                packages = new[]
                {
                    new { url = "https://" + (scenario == "otherHost" ? "cnb.cool.example.org" : "cnb.cool") +
                        "/Yourkaikai/Melos/-/releases" + path, size = 180L, sha256 = digest },
                    new { url = "https://github.com/Yourkaikai/Melos/releases" + path, size = 180L,
                        sha256 = scenario == "hashMismatch" ? new string('b', 64) : digest }
                }
            });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(scenario == "invalid" ? "{}" : text) };
        }));
        var result = await new UpdateManifestClient(http).FetchAsync("Melos/2.0.17", default);
        Assert.AreEqual(expected, result.Succeeded);
        if (!expected) return;
        Assert.AreEqual(UpdateManifestClient.ResolveEndpoints()[3], result.Endpoint);
        Assert.AreEqual(2, result.Manifest!.Packages.Count);
        Assert.IsTrue(UpdateVersionPolicy.IsUpdateAvailable("2.0.17", result.Manifest.Version));
    }

    private sealed class FallbackResponses : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var host = request.RequestUri!.Host;
            if (host == "api.github.com")
            {
                Assert.AreEqual("application/vnd.github.raw+json", request.Headers.Accept.Single().MediaType);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            }

            Assert.AreNotEqual("cnb.cool", host, "A working GitHub fallback must not contact the mirror.");
            var version = host == "yourkaikai.github.io" ? "1.1.2" : "1.1.3";
            var manifest = System.Text.Json.JsonSerializer.Serialize(new { product = "melos", version });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) });
        }
    }

    [TestMethod]
    public void Bug986_ProductionNeverTrustsInheritedManifestOverrides()
    {
        var previous = Environment.GetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                UpdateManifestClient.ManifestUrlOverrideVariable,
                "  http://127.0.0.1:8080/latest.json  ");

            var endpoints = UpdateManifestClient.ResolveEndpoints();

            Assert.AreEqual(4, endpoints.Count);
            Assert.IsTrue(endpoints.All(endpoint => endpoint.StartsWith("https://", StringComparison.Ordinal)));
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, previous);
        }
    }

    [DataTestMethod]
    [DataRow(@"\\offline.invalid\release\latest.json")]
    [DataRow(@"\\?\C:\latest.json")]
    [DataRow(@"\\.\C:\latest.json")]
    [DataRow("file://offline.invalid/share/latest.json")]
    public async Task Bug986_ExplicitFixturesCannotUseNetworkOrDevicePaths(string endpoint)
    {
        using var http = new HttpClient(new ManifestResponses(_ => throw new AssertFailedException("Unexpected request")));
        var result = await new UpdateManifestClient(() => endpoint, http).FetchAsync("Melos/2.0", default);
        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual("Update.Reason.ManifestEndpointInvalid", result.FailureDetail?.Key);
    }
}
