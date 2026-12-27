using System.Net;
using System.Net.Http;
using System.Text.Json;
using AFMediaBar.Classes.Services.Updates;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class UpdateResilienceTests
{
    [TestMethod]
    public void Bug987_WeakLinksKeepProgressAndAddWorkersOnlyWhenBandwidthAllows()
    {
        const int kib = 1024;
        Assert.AreEqual(1, UpdateRangeDownload.HelperLimit(5 * 120 * kib, 5));
        Assert.AreEqual(4, UpdateRangeDownload.HelperLimit(10 * 1024 * kib, 10));
        Assert.AreEqual(10, UpdateRangeDownload.HelperLimit(30 * 1024 * kib, 10));
        Assert.IsFalse(UpdateRangeDownload.ShouldChangeRoute(600 * kib, 6, 0));
        Assert.IsFalse(UpdateRangeDownload.ShouldChangeRoute(600 * kib, 6, 110 * kib));
        Assert.IsTrue(UpdateRangeDownload.ShouldChangeRoute(600 * kib, 6, 1024 * kib));
        Assert.IsFalse(UpdateRangeDownload.ShouldChangeRoute(600 * kib, 4, 1024 * kib));
    }

    private sealed class Proxy(Uri? selected, bool bypass = false) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public bool IsBypassed(Uri host) => bypass;
        public Uri? GetProxy(Uri destination) => selected;
    }

    [TestMethod]
    public void Bug988_WindowsProxyMayReturnNoRouteEvenWhenIsBypassedIsFalse()
    {
        var target = new Uri("https://github.com/example.exe");
        Assert.IsFalse(UpdatePackageDownloader.HasProxyRoute(new Proxy(new Uri("http://localhost:8080"), true), target));
        Assert.IsFalse(UpdatePackageDownloader.HasProxyRoute(new Proxy(null), target));
        Assert.IsFalse(UpdatePackageDownloader.HasProxyRoute(new Proxy(target), target));
        Assert.IsTrue(UpdatePackageDownloader.HasProxyRoute(new Proxy(new Uri("http://127.0.0.1:8080")), target));
    }

    [TestMethod]
    public void Bug989_PrereleaseRetainsItsLabelAndMirrorsShareTheFirstDeclaredSize()
    {
        Assert.AreEqual("V2.0.22-test.8", UpdateVersionPolicy.FormatDisplay("2.0.22-test.8+local"));
        Assert.AreEqual("V2.0.22", UpdateVersionPolicy.FormatDisplay("2.0.22+build"));
        Assert.AreEqual("https://example.org:8443/", GitHubAcceleratorPolicy.NormalizeTemplate("https://example.org:8443/"));
        Assert.AreEqual("", GitHubAcceleratorPolicy.NormalizeTemplate("https://user@example.org/"));
        var sha256 = new string('a', 64);
        var json = JsonSerializer.Serialize(new
        {
            version = "2.0.22",
            packages = new object[]
            {
                new { url = "https://a.example/setup.exe", sha256 },
                new { url = "https://b.example/setup.exe", sha256, size = 100 },
                new { url = "https://c.example/setup.exe", sha256, size = 120 }
            }
        });
        Assert.AreEqual(2, UpdateManifestParser.Parse(json).Manifest!.Packages.Count);
        Assert.IsTrue(UpdateManifestParser.Parse(json).Manifest!.Packages.All(p => p.Size == 100));
    }

    private sealed class AssetRedirect(bool loop) : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (Requests == 1 || loop)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://release-assets.githubusercontent.com/release?id=example");
                return Task.FromResult(redirect);
            }
            Assert.AreEqual(32L, request.Headers.Range?.Ranges.Single().From);
            Assert.AreEqual("\"v22\"", request.Headers.IfRange?.EntityTag?.Tag);
            Assert.IsFalse(request.Headers.Contains("Cookie"));
            Assert.IsFalse(request.Headers.Contains("Authorization"));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent));
        }
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Bug990_BoundedAssetRedirectsKeepTheRangeButNoCredentials(bool loop)
    {
        using var transport = UpdatePackageDownloader.CreateDownloadHandler();
        Assert.IsFalse(transport.UseCookies);
        Assert.IsFalse(transport.AllowAutoRedirect);
        var asset = new AssetRedirect(loop);
        using var client = new HttpClient(new UpdatePackageRedirectHandler(asset));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://github.com/example/setup.exe");
        request.Headers.Range = new(32, 100);
        request.Headers.IfRange = new("\"v22\"");
        request.Headers.Add("Cookie", "private=1");
        request.Headers.Authorization = new("Bearer", "placeholder");
        using var response = await client.SendAsync(request);
        Assert.AreEqual(loop ? HttpStatusCode.Found : HttpStatusCode.PartialContent, response.StatusCode);
        Assert.AreEqual(loop ? 6 : 2, asset.Requests);
    }

    [TestMethod]
    public void Bug990_AcceleratorsCannotRedirectDownloadsToAnArbitraryOrigin()
    {
        var proxy = new Uri("https://proxy.example/setup.exe");
        foreach (var target in new[] { "https://other.example/", "http://github.com/", "https://127.0.0.1/",
            "https://[::1]/", "https://10.0.0.3/", "https://updates.local/", "https://user@github.com/" })
            Assert.IsFalse(UpdatePackageRedirectHandler.CanRedirect(proxy, new Uri(target)), target);
        Assert.IsTrue(UpdatePackageRedirectHandler.CanRedirect(proxy, new Uri("https://objects.githubusercontent.com/asset")));
        Assert.IsTrue(UpdatePackageRedirectHandler.CanRedirect(new Uri("https://cnb.cool./asset"),
            new Uri("https://asset.cnb.cool/asset?signature=temporary")));
        Assert.IsTrue(UpdatePackageRedirectHandler.CanRedirect(new Uri("https://cnb.cool/asset"),
            new Uri("https://bucket.cos.ap-shanghai.myqcloud.com/file")));
        Assert.IsFalse(UpdatePackageRedirectHandler.CanRedirect(new Uri("https://cnb.cool/asset"),
            new Uri("https://asset.example.org/asset?signature=temporary")));
    }
}
