using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class LrclibExactLookupTests
{
    private static readonly LyricsRequest Track = new("Song", "Artist", "Album", 216, null);

    [TestMethod]
    public async Task ExactHitUsesSingleRequestAndKeepsCommunityConfidenceCeiling()
    {
        using var handler = new Reply((_, _) => Json(Item()));
        using var client = new HttpClient(handler);
        var result = await new LrclibLyricsProvider(client).GetLyricsAsync(Track, CancellationToken.None);

        Assert.AreEqual("LRCLIB:11", result?.TimingKey);
        Assert.AreEqual(70, result!.MatchScore);
        Assert.AreEqual("/api/get?track_name=Song&artist_name=Artist&album_name=Album&duration=216",
            handler.Calls.Single().PathAndQuery);
    }

    [DataTestMethod]
    [DataRow("404")]
    [DataRow("503")]
    [DataRow("malformed")]
    [DataRow("wrong album")]
    [DataRow("wrong timing")]
    [DataRow("plain only")]
    public async Task UnsafeOrEmptyExactResponseUsesExistingSearch(string scenario)
    {
        using var handler = new Reply((uri, _) => uri.AbsolutePath == "/api/search" ? Json(new[] { Item() })
            : scenario switch
            {
                "404" => new HttpResponseMessage(HttpStatusCode.NotFound),
                "503" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                "malformed" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>") },
                "wrong album" => Json(Item(album: "Live")),
                "wrong timing" => Json(Item(duration: 219)),
                _ => Json(Item(synced: null))
            });
        using var client = new HttpClient(handler);
        var result = await new LrclibLyricsProvider(client).GetLyricsAsync(Track, CancellationToken.None);
        Assert.AreEqual("LRCLIB:11", result?.TimingKey);
        CollectionAssert.AreEqual(new[] { "/api/get", "/api/search" }, handler.Calls.Select(u => u.AbsolutePath).ToArray());
    }

    [TestMethod]
    public async Task NoTimingSkipsExactAndConfirmedInstrumentalStopsFallback()
    {
        using var handler = new Reply((uri, _) => uri.AbsolutePath == "/api/search" ? Json(new[] { Item() }) : Json(Item(instrumental: true)));
        using var client = new HttpClient(handler);
        var provider = new LrclibLyricsProvider(client);
        Assert.IsNotNull(await provider.GetLyricsAsync(Track with { DurationSeconds = null }, CancellationToken.None));
        Assert.IsNull(await provider.GetLyricsAsync(Track, CancellationToken.None));
        CollectionAssert.AreEqual(new[] { "/api/search", "/api/get" }, handler.Calls.Select(u => u.AbsolutePath).ToArray());
    }

    [TestMethod]
    public async Task LocalTimeoutFallsBackButCallerCancellationDoesNot()
    {
        using var caller = new CancellationTokenSource();
        using var handler = new Reply((uri, token) =>
        {
            if (uri.AbsolutePath == "/api/search") return Json(new[] { Item() });
            if (uri.Query.Contains("Cancel")) caller.Cancel();
            throw new OperationCanceledException(token);
        });
        using var client = new HttpClient(handler);
        var provider = new LrclibLyricsProvider(client);
        Assert.IsNotNull(await provider.GetLyricsAsync(Track, CancellationToken.None));
        try
        {
            await provider.GetLyricsAsync(Track with { Title = "Cancel" }, caller.Token);
            Assert.Fail("The caller cancellation was ignored.");
        }
        catch (OperationCanceledException) { }
        CollectionAssert.AreEqual(new[] { "/api/get", "/api/search", "/api/get" }, handler.Calls.Select(u => u.AbsolutePath).ToArray());
    }

    private static object Item(string album = "Album", double duration = 216, bool instrumental = false,
        string? synced = "[00:01.00]test") => new
        {
            id = 11, trackName = "Song", artistName = "Artist", albumName = album, duration, instrumental,
            syncedLyrics = synced, plainLyrics = "plain"
        };

    private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private sealed class Reply(Func<Uri, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add(request.RequestUri!);
            return Task.FromResult(respond(request.RequestUri!, cancellationToken));
        }
    }
}
