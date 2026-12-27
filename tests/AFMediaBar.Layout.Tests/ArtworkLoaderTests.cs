using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Services;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Utils;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>SMTC 缩略图解码容错测试：确保损坏或空封面不会中断媒体快照发布。 / SMTC thumbnail decoding resilience tests.</summary>
[TestClass]
public sealed class ArtworkLoaderTests
{
    [TestMethod]
    public void DecodeThumbnailBytesReturnsNullForEmptyData()
    {
        Assert.IsNull(ArtworkLoader.DecodeThumbnailBytes([]));
    }

    [TestMethod]
    public void DecodeThumbnailBytesReturnsNullInsteadOfThrowingForCorruptPayload()
    {
        var corrupt = new byte[] { 0x00, 0x01, 0x02, 0xFF, 0xFE, 0x42, 0x43, 0x44 };
        var image = ArtworkLoader.DecodeThumbnailBytes(corrupt);
        Assert.IsNull(image);
    }

    private static byte[] CreatePng()
    {
        var wb = new WriteableBitmap(2, 2, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[2 * 2 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xD0;
            pixels[i + 1] = 0x90;
            pixels[i + 2] = 0x40;
            pixels[i + 3] = 0xFF;
        }
        wb.WritePixels(new System.Windows.Int32Rect(0, 0, 2, 2), pixels, 8, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Bug615_RemoteCoverDecodesWithoutPublishingAndRejectsExcessiveSizeBeforeBody(bool oversized)
    {
        var png = CreatePng();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var currentHash = ArtworkLoader.CurrentThumbnailHash;
        var endpoint = (IPEndPoint)listener.LocalEndpoint;
        using var transport = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(endpoint, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
        }) { MaxResponseContentBufferSize = 16 * 1024 * 1024 };
        var request = ArtworkLoader.GetImageFromUrlAsync("http://cover.example/cover.png", stop.Token, transport);
        using var socket = await listener.AcceptTcpClientAsync(stop.Token);
        using var stream = socket.GetStream();
        using var reader = new StreamReader(stream);
        while (!string.IsNullOrEmpty(await reader.ReadLineAsync(stop.Token))) { }
        var length = oversized ? 16 * 1024 * 1024 + 1 : png.Length;
        var headers = $"HTTP/1.1 200 OK\r\nContent-Type: image/png\r\nContent-Length: {length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), stop.Token);
        // Keep the socket open without sending a large body. The client must reject on the headers alone.
        if (!oversized) await stream.WriteAsync(png, stop.Token);
        var image = await request;
        Assert.AreEqual(currentHash, ArtworkLoader.CurrentThumbnailHash);
        if (oversized)
        {
            Assert.IsNull(image);
            return;
        }
        Assert.IsNotNull(image);
        Assert.IsTrue(image.IsFrozen);
        Assert.AreEqual(2, image.PixelWidth);
        Assert.IsTrue(ArtworkLoader.TryGetThumbnailHash(image, out _));
    }

    private sealed class CoverHandler(Func<Uri, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal List<string> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Calls.Add(uri.AbsoluteUri);
            return Task.FromResult(respond(uri));
        }
    }

    [TestMethod]
    public async Task Bug1374_OnlyExactQQAlbumUrlsUseTheCatalogAndNeverFollowRedirects()
    {
        const string prefix = "https://y.gtimg.cn/music/photo_new/T002R800x800M000";
        const string cover = prefix + "Album123.jpg";
        foreach (var untrusted in new[] { prefix + ".jpg", prefix + "../a.jpg", cover + "?url=x",
            prefix + "a%2Fb.jpg", prefix + new string('a', 49) + ".jpg",
            cover.Replace("https:", "http:"), cover.Replace(".cn/", ".cn.example/"), cover + "#x" })
            Assert.IsFalse(OnlineArtworkService.IsQQAlbumUrl(untrusted));
        Assert.IsTrue(OnlineArtworkService.IsQQAlbumUrl(cover));
        using var redirect = new CoverHandler(_ => new HttpResponseMessage(HttpStatusCode.Redirect)
            { Headers = { Location = new Uri("https://other.example/cover.jpg") } });
        using var client = new HttpClient(redirect);
        Assert.IsNull(await OnlineArtworkService.DownloadCatalogImageAsync(cover, default, client));
        CollectionAssert.AreEqual(new[] { cover }, redirect.Calls);
        var png = CreatePng();
        using var valid = new CoverHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new ByteArrayContent(png) });
        using var catalog = new HttpClient(valid);
        var image = await OnlineArtworkService.DownloadCatalogImageAsync(cover, default, catalog);
        Assert.IsNotNull(image);
        Assert.IsTrue(image.IsFrozen);
        CollectionAssert.AreEqual(new[] { cover }, valid.Calls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Bug1370_AlbumArtworkRetainsOriginalForResizeFailure(bool corrupt)
    {
        using var doc = JsonDocument.Parse("""{"songs":[{"album":{"name":"Live","picUrl":"https://p1.music.126.net/a.jpg"}}]}""");
        Assert.IsNull(OnlineArtworkService.ReadNetEaseArtworkUrl(doc.RootElement, "Studio"));
        var raw = OnlineArtworkService.ReadNetEaseArtworkUrl(doc.RootElement, "Live");
        Assert.AreEqual("https://p1.music.126.net/a.jpg", raw);
        var png = CreatePng();
        var handler = new CoverHandler(uri => uri.Query.Length == 0
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(png) }
            : corrupt ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new HttpClient(handler);
        var image = await ArtworkLoader.GetImageFromUrlAsync(raw!, default, client);
        CollectionAssert.AreEqual(new[] { raw + "?param=800y800", raw }, handler.Calls);
        Assert.IsNotNull(image);
        Assert.IsTrue(image.IsFrozen);
    }

    [TestMethod]
    [DataRow("?param=300y300", 1)]
    [DataRow("?signature=abc", 1)]
    [DataRow("", 2)]
    public async Task Bug1370_ExistingQueriesAndRedirectsNeverRetryTheSameAddress(string query, int calls)
    {
        const string raw = "https://p1.music.126.net/a.jpg";
        var handler = new CoverHandler(uri => uri.Query == "?param=800y800"
            ? new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri(raw) } }
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        using var client = new HttpClient(handler);
        Assert.IsNull(await ArtworkLoader.GetImageFromUrlAsync(raw + query, default, client));
        Assert.AreEqual(calls, handler.Calls.Count);
        Assert.AreEqual(raw + query, handler.Calls[^1]);
    }

    [TestMethod]
    public async Task Bug1370_CancelledResizeNeverStartsTheOriginalRequest()
    {
        using var stop = new CancellationTokenSource();
        var handler = new CoverHandler(_ =>
        {
            stop.Cancel();
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        try
        {
            await ArtworkLoader.GetImageFromUrlAsync("https://p1.music.126.net/a.jpg", stop.Token, client);
            Assert.Fail("Cancellation should propagate.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Assert.AreEqual(1, handler.Calls.Count);
    }

    [TestMethod]
    public void DecodeThumbnailBytesDecodesAndCachesValidPng()
    {
        var pngBytes = CreatePng();

        ArtworkLoader.ClearCache();
        var first = ArtworkLoader.DecodeThumbnailBytes(pngBytes);
        var second = ArtworkLoader.DecodeThumbnailBytes(pngBytes);

        Assert.IsNotNull(first);
        Assert.IsTrue(first.IsFrozen);
        Assert.AreSame(first, second);
    }

    [TestMethod]
    public void DecodeThumbnailBytes_GrayscaleJpegWithMalformedIccProfile_FallsBackToIgnoreColorProfile_Bug102()
    {
        // Reproduces BUG-102 (e.g. Taylor Swift "folklore" / "seven"): a valid Gray8 JPEG carrying a
        // truncated/malformed APP2 ICC_PROFILE segment crashes standard WPF BitmapImage inside
        // BitmapFrameDecode.get_ColorContexts() with WINCODEC_ERR_STREAMREAD (0x88982F72).
        var wb = new WriteableBitmap(16, 16, 96, 96, PixelFormats.Gray8, null);
        var pixels = new byte[16 * 16];
        for (int i = 0; i < pixels.Length; i++)
            pixels[i] = (byte)((i * 17) & 0xFF);
        wb.WritePixels(new System.Windows.Int32Rect(0, 0, 16, 16), pixels, 16, 0);

        var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
        encoder.Frames.Add(BitmapFrame.Create(wb));
        using var raw = new MemoryStream();
        encoder.Save(raw);
        var jpeg = raw.ToArray();

        // Inject a truncated/malformed APP2 ICC_PROFILE segment (valid header declaring larger size
        // than payload, reproducing WINCODEC_ERR_STREAMREAD 0x88982F72 in BitmapFrameDecode.get_ColorContexts()
        // as seen on real QQ Music covers such as Taylor Swift "folklore" / "seven").
        var iccPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "spool", "drivers", "color", "sRGB Color Space Profile.icm");
        byte[] iccProfile = File.Exists(iccPath)
            ? File.ReadAllBytes(iccPath)[..256]
            : new byte[256];
        // Ensure declared ICC size (big-endian 4088 bytes) exceeds actual APP2 payload (256 bytes) -> triggers WIC ColorContext stream read error.
        iccProfile[0] = 0x00; iccProfile[1] = 0x00; iccProfile[2] = 0x0F; iccProfile[3] = 0xF8;
        System.Text.Encoding.ASCII.GetBytes("mntrRGB XYZ ").CopyTo(iccProfile, 12);
        System.Text.Encoding.ASCII.GetBytes("acsp").CopyTo(iccProfile, 36);

        byte[] app2Prefix = [(byte)'I', (byte)'C', (byte)'C', (byte)'_', (byte)'P', (byte)'R', (byte)'O', (byte)'F', (byte)'I', (byte)'L', (byte)'E', 0x00, 0x01, 0x01];
        int segLen = app2Prefix.Length + iccProfile.Length + 2;
        using var injected = new MemoryStream(jpeg.Length + segLen + 2);
        injected.Write(jpeg, 0, 2); // FF D8
        injected.WriteByte(0xFF);
        injected.WriteByte(0xE2);
        injected.WriteByte((byte)(segLen >> 8));
        injected.WriteByte((byte)(segLen & 0xFF));
        injected.Write(app2Prefix, 0, app2Prefix.Length);
        injected.Write(iccProfile, 0, iccProfile.Length);
        injected.Write(jpeg, 2, jpeg.Length - 2);
        var brokenIccJpeg = injected.ToArray();

        ArtworkLoader.ClearCache();
        var decoded = ArtworkLoader.DecodeThumbnailBytes(brokenIccJpeg);

        Assert.IsNotNull(decoded, "BUG-102 regression: Gray8 JPEG with malformed ICC profile must decode cleanly via IgnoreColorProfile fallback.");
        Assert.AreEqual(16, decoded.PixelWidth);
        Assert.AreEqual(16, decoded.PixelHeight);
        Assert.IsTrue(decoded.IsFrozen);

        // Source-level invariant: ArtworkLoader must retain IgnoreColorProfile retry fallback and
        // MediaSnapshotBuilder must never permanently cache null online artwork misses.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "AFMediaBar.slnx")))
            dir = dir.Parent;
        Assert.IsNotNull(dir);

        var loaderCode = File.ReadAllText(Path.Combine(dir.FullName, "src", "AFMediaBar", "Classes", "Utils", "ArtworkLoader.cs"));
        var builderCode = File.ReadAllText(Path.Combine(dir.FullName, "src", "AFMediaBar", "Classes", "Services", "Media", "MediaSnapshotBuilder.cs"));
        StringAssert.Contains(loaderCode, "BitmapCreateOptions.IgnoreColorProfile",
            "BUG-102 regression: ArtworkLoader must retry WIC decode with IgnoreColorProfile when ColorContext fails.");
        Assert.IsFalse(builderCode.Contains("SetOnlineArtworkCached(key, null)", StringComparison.Ordinal),
            "BUG-102 regression: MediaSnapshotBuilder must not permanently poison _artworkCache with null on transient online failures.");
    }
}
