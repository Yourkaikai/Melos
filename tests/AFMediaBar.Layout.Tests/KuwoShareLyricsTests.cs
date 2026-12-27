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

    [DataTestMethod]
    [DataRow("分享张杰的单曲《这里是神奇的赛尔号》: https://www.kuwo.cn/play_detail/228908（来自@酷我音乐）", true, "228908")]
    [DataRow("快来酷我听歌 https://m.kuwo.cn/h5app/single/228908。", true, "228908")]
    [DataRow("【酷我音乐】https://m.kuwo.cn/newh5app/play_detail/228908?from=share！", true, "228908")]
    [DataRow("https://evil.test/?url=https://www.kuwo.cn/play_detail/228908", false, "")]
    public void ExtractsMobileAndCopyWrappedKuwoLinksWhileRejectingSpoofs(string input, bool accepted, string expectedId)
    {
        Assert.AreEqual(accepted, KuwoShareLyrics.TryTrackId(input, out var id));
        Assert.AreEqual(expectedId, id);
    }

    [TestMethod]
    public void MultiArtistSeparatorsMatchEquivalentlyAndNullDataStatus301ReturnsNullSafely()
    {
        var multi = Recording with { Artist = "周杰伦 / 杨瑞代" };
        var matched = KuwoShareLyrics.Parse(
            Encoding.UTF8.GetBytes(Fixture(artist: "周杰伦&杨瑞代")),
            multi,
            "228908");
        Assert.IsNotNull(matched);
        Assert.AreEqual("KuwoShare:228908", matched.TimingKey);

        // Missing a collaborator must still be rejected.
        Assert.IsNull(KuwoShareLyrics.Parse(
            Encoding.UTF8.GetBytes(Fixture(artist: "周杰伦&杨瑞代")),
            Recording with { Artist = "周杰伦" },
            "228908"));

        // Real Kuwo status=301 / data=null response must return null cleanly without throwing.
        var notFoundPayload = Encoding.UTF8.GetBytes("""{"data":null,"msg":"音乐查询失败","status":301}""");
        Assert.IsNull(KuwoShareLyrics.Parse(notFoundPayload, Recording, "324244"));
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

    [TestMethod]
    public void Bug1252_OutOfOrderRowsAndPreviewDuration()
    {
        var bytes = Encoding.UTF8.GetBytes(Fixture().Replace("1.250", "21.250"));
        var result = KuwoShareLyrics.Parse(bytes, Recording with { Duration = 30 }, "228908");
        Assert.AreEqual("second test line", result?.Document.Lines[0].Text);
        Assert.AreEqual("first test line", result?.Document.Lines[1].Text);
    }
}
