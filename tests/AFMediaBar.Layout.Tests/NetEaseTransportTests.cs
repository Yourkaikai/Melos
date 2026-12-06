using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NetEaseTransportTests
{
    [DataRow("play", "resume")]
    [DataRow("pause", "pause")]
    [DataRow("previous", "previous")]
    [DataRow("next", "next")]
    [TestMethod]
    public void UsesTheClientProtocolForAbsolutePlaybackAndSkips(string action, string protocolCommand)
    {
        var url = NetEaseTransport.GetProtocolUrl(action);
        Assert.IsNotNull(url);
        const string scheme = "orpheus://";
        StringAssert.StartsWith(url, scheme);
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(url[scheme.Length..]));
        Assert.AreEqual($$"""{"cmd":"{{protocolCommand}}"}""", json);
    }

    [TestMethod]
    public async Task UnspecifiedPlaybackTargetDoesNotStartAClient()
    {
        Assert.IsNull(await NetEaseTransport.TrySendAsync("toggle", 0));
    }

    [DataRow("next")]
    [DataRow("previous")]
    [DataRow("play")]
    [DataRow("pause")]
    [TestMethod]
    public async Task BackgroundPlaybackNeverLaunchesTheProtocol(string action)
    {
        Assert.IsNull(await NetEaseTransport.TrySendForegroundProtocolAsync(NetEaseTransport.GetProtocolUrl(action),
            () => false, () => throw new AssertFailedException("A background command reached the protocol launcher.")));
    }

    [TestMethod]
    public async Task ReturningToAnotherAppDuringLookupCancelsTheProtocol()
    {
        var foreground = true;
        Assert.IsNull(await NetEaseTransport.TrySendForegroundProtocolAsync(NetEaseTransport.GetProtocolUrl("next"),
            () => foreground, () =>
            {
                foreground = false;
                // A real, harmless executable makes accidental dispatch distinguishable from cancellation.
                return Path.Combine(Environment.SystemDirectory, "where.exe");
            }));
        Assert.IsFalse(foreground);
    }

    [DataRow(0d)]
    [DataRow(86.525d)]
    [TestMethod]
    public void EncodesASeekAsAbsoluteSeconds(double position)
    {
        const string scheme = "orpheus://";
        var url = NetEaseTransport.GetSeekProtocolUrl(position);
        Assert.IsNotNull(url);
        StringAssert.StartsWith(url, scheme);
        using var json = JsonDocument.Parse(Convert.FromBase64String(url[scheme.Length..]));
        Assert.AreEqual("seek", json.RootElement.GetProperty("cmd").GetString());
        Assert.AreEqual(position, json.RootElement.GetProperty("value").GetDouble());
    }

    [DataRow(-1d)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    [TestMethod]
    public async Task InvalidSeekIsRejectedBeforeDispatch(double position)
    {
        Assert.IsNull(await NetEaseTransport.TrySeekAsync(position, 0, () =>
            throw new AssertFailedException("The request should not reach the client guard.")));
    }

    [DataRow("cloudmusic", true)]
    [DataRow("cloudmusic.exe", true)]
    [DataRow(@"{6D809377-6AF0-444B-8957-A3773F02200E}\NetEase\CloudMusic\cloudmusic.exe", true)]
    [DataRow("NetEase.CloudMusic_Web!App", false)]
    [DataRow("Chrome.CloudMusic", false)]
    [DataRow("Tencent.QQMusic", false)]
    [TestMethod]
    public void OnlyNativeClientIdentifiersUseDirectControl(string sourceId, bool matches)
    {
        Assert.AreEqual(matches, NetEaseTransport.IsSource(sourceId));
    }

    [DataRow("\"C:\\Program Files\\NetEase\\cloudmusic.exe\"--webcmd=\"%1\"", true)]
    [DataRow("\"C:\\Program Files\\NetEase\\cloudmusic.exe\" --webcmd=\"%1\"", true)]
    [DataRow("\"C:\\Other Install\\NetEase\\cloudmusic.exe\"--webcmd=\"%1\"", false)]
    [DataRow("\"C:\\Program Files\\NetEase\\cloudmusic.exe\"--webcmd=\"%1\" --other", false)]
    [TestMethod]
    public void ProtocolHandlerMustBelongToTheRunningClient(string registration, bool matches)
    {
        const string path = @"C:\Program Files\NetEase\cloudmusic.exe";
        Assert.AreEqual(matches, NetEaseTransport.MatchesProtocolHandler(registration, path));
    }
}
