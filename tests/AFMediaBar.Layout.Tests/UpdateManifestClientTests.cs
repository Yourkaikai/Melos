using System;
using System.Net;
using System.Net.Http;
using AFMediaBar.Classes.Services.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 更新清单端点解析：主地址与一方 GitHub Pages 回退地址顺序，以及环境变量覆盖行为。
/// Update manifest endpoint resolution: primary and first-party GitHub Pages fallback ordering plus environment override.
/// </summary>
[TestClass]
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

            Assert.AreEqual(3, endpoints.Count);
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

            var version = host == "yourkaikai.github.io" ? "1.1.2" : "1.1.3";
            var manifest = System.Text.Json.JsonSerializer.Serialize(new { product = "melos", version });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) });
        }
    }

    /// <summary>测试/验收覆盖变量仍完全替换默认端点列表，不会悄悄回退到线上地址。/ The override variable still replaces the entire endpoint list without falling back to live URLs.</summary>
    [TestMethod]
    public void ResolveEndpoints_EnvironmentOverrideReplacesAllDefaults()
    {
        var previous = Environment.GetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable);
        try
        {
            Environment.SetEnvironmentVariable(
                UpdateManifestClient.ManifestUrlOverrideVariable,
                "  http://127.0.0.1:8080/latest.json  ");

            var endpoints = UpdateManifestClient.ResolveEndpoints();

            Assert.AreEqual(1, endpoints.Count);
            Assert.AreEqual("http://127.0.0.1:8080/latest.json", endpoints[0]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(UpdateManifestClient.ManifestUrlOverrideVariable, previous);
        }
    }
}
