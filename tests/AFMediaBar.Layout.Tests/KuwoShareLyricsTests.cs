using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class KuwoShareLyricsTests
{
    private const string Link = "https://www.kuwo.cn/play_detail/228908";
    private static readonly MediaSnapshot Recording = MediaSnapshot.Disconnected with
        { IsConnected = true, SourceId = "KwMusic.exe", Title = "Demo (Studio)", Artist = "Artist", Duration = 269 };

    [DataTestMethod]
    [DataRow(Link, true)]
    [DataRow("https://kuwo.cn/yinyue/228908/?tag=music", true)]
    [DataRow("https://m.kuwo.cn/play_detail/228908#song", true)]
    [DataRow("http://www.kuwo.cn/play_detail/228908", false)]
    [DataRow("https://fakekuwo.cn/play_detail/228908", false)]
    [DataRow("https://www.kuwo.cn.evil.test/play_detail/228908", false)]
    [DataRow("https://anything@www.kuwo.cn/play_detail/228908", false)]
    [DataRow("https://www.kuwo.cn:443/play_detail/228908", false)]
    [DataRow("https://www.kuwo.cn/x/../play_detail/228908", false)]
    [DataRow("https://www.kuwo.cn/playlist_detail/228908", false)]
    public void OnlyExplicitOfficialSongUrlsAreAccepted(string url, bool accepted)
    {
        Assert.AreEqual(accepted, KuwoShareLyrics.TryTrackId(url, out var id));
        Assert.AreEqual(accepted ? "228908" : "", id);
    }

    [TestMethod]
    public async Task ReturnsVerifiedLineTimingFromOneFixedHost()
    {
        using var handler = new Reply(() => new(HttpStatusCode.OK) { Content = new StringContent(Fixture(), Encoding.UTF8, "application/json") });
        using var client = new HttpClient(handler);
        var result = await KuwoShareLyrics.FetchAsync(client, Link, Recording, CancellationToken.None);
        Assert.IsNotNull(result);
        Assert.AreEqual("KuwoShare:228908", result.TimingKey);
        Assert.AreEqual(LyricsSyncType.LineSynced, result.Document.SyncType);
        Assert.AreEqual(2, result.Document.Lines.Count);
        Assert.AreEqual(1.25, result.Document.Lines[0].Start, 0.001);
        Assert.AreEqual(9.75, result.Document.Lines[1].Start, 0.001);
        Assert.AreEqual("https://m.kuwo.cn/newh5/singles/songinfoandlrc?musicId=228908", handler.Calls.Single());
    }

    [DataTestMethod]
    [DataRow("228909","MUSIC_228908","Demo (Studio)","Artist","269")]
    [DataRow("228908","MUSIC_228909","Demo (Studio)","Artist","269")]
    [DataRow(null,null,"Demo (Studio)","Artist","269")]
    [DataRow("228908","MUSIC_228908","Demo (Live)","Artist","269")]
    [DataRow("228908","MUSIC_228908","Demo (Studio)","Someone else","269")]
    [DataRow("228908","MUSIC_228908","Demo (Studio)","","269")]
    [DataRow("228908","MUSIC_228908","Demo (Studio)","Artist","120")]
    [DataRow("228908","MUSIC_228908","Demo (Studio)","Artist","NaN")]
    public void DoesNotAcceptMismatchOrIncompleteIdentity(string? id, string? rid, string title, string artist, string duration)
    {
        Assert.IsNull(KuwoShareLyrics.Parse(Encoding.UTF8.GetBytes(Fixture(id,rid,title,artist,duration)), Recording, "228908"));
    }

    [TestMethod]
    public async Task DoesNotFollowRedirectOrUseWrongPlayer()
    {
        using var handler = new Reply(() => new(HttpStatusCode.Redirect) { Headers = { Location = new("https://example.org") } });
        using var client = new HttpClient(handler);
        Assert.IsNull(await KuwoShareLyrics.FetchAsync(client, Link, Recording with { SourceId = "QQMusic.exe" }, CancellationToken.None));
        Assert.AreEqual(0,handler.Calls.Count);
        Assert.IsNull(await KuwoShareLyrics.FetchAsync(client, Link, Recording, CancellationToken.None));
        Assert.AreEqual(1,handler.Calls.Count);
    }

    private static string Fixture(string? id="228908", string? rid="MUSIC_228908", string songName="Demo (Studio)",
        string artist="Artist", string duration="269") => JsonSerializer.Serialize(new
        {
            status = 200,
            data = new
            {
                songinfo = new { id,musicrId=rid,songName,artist,duration },
                lrclist = new[] { new {lineLyric="first test line",time="1.250"}, new {lineLyric="second test line",time="9.750"} }
            }
        });

    private sealed class Reply(Func<HttpResponseMessage> factory) : HttpMessageHandler
    {
        internal List<string> Calls { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add(message.RequestUri!.AbsoluteUri);
            return Task.FromResult(factory());
        }
    }
}
