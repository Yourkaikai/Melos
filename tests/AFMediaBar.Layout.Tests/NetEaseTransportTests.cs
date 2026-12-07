using System.Text;
using System.Text.Json;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NetEaseTransportTests
{
    [TestMethod]
    public void NativeSkipPublishesNewTrackEvenIfTheProviderRepeatsThePreviousTrack()
    {
        var old = MediaSnapshot.Disconnected with
        {
            IsConnected = true, IsPlaying = false, Title = "99", Artist = "TizzyT", SourceId = "cloudmusic",
            Duration = 282, Position = 160
        };
        var native = old with { SourceId = "cloudmusic.exe", IsPlaying = true, Title = "一半一半",
            Artist = "Top Barry / INDEcompany", Position = 0, Duration = 0 };
        var observed = DateTimeOffset.UtcNow;
        var merged = NetEaseTransport.MergeReadback(old, native, observed);
        Assert.AreEqual(native.Title, merged.Title);
        Assert.AreEqual(0, merged.Position);
        Assert.IsTrue(merged.IsPlaying);
        Assert.AreEqual("cloudmusic", merged.SourceId);
        var ready = old with { Title = native.Title, Artist = "Top Barry,INDEcompany", IsPlaying = true,
            Position = 0.52, Duration = 235.3, TimelineUpdatedAt = observed.AddMilliseconds(150) };
        Assert.AreSame(ready, NetEaseTransport.MergeReadback(ready, native, observed));
    }

    [TestMethod]
    public void NativeResumeKeepsTheRichTrackAndStartsItsClockAtTheReadback()
    {
        var observed = DateTimeOffset.UtcNow;
        var paused = MediaSnapshot.Disconnected with { IsConnected = true, SourceId = "cloudmusic", Title = "一半一半",
            Artist = "Top Barry,INDEcompany", Duration = 235.3, Position = 158.5, TimelineUpdatedAt = observed.AddMinutes(-2) };
        var native = paused with { SourceId = "cloudmusic.exe", Artist = "Top Barry / INDEcompany",
            IsPlaying = true, Duration = 0, Position = 0 };
        var shown = NetEaseTransport.MergeReadback(paused, native, observed);
        Assert.IsTrue(shown.IsPlaying);
        Assert.AreEqual(paused.Artist, shown.Artist);
        Assert.AreEqual(158.5, shown.Position);
        Assert.AreEqual(235.3, shown.Duration);
        Assert.AreEqual(observed, shown.TimelineUpdatedAt);
    }

    [TestMethod]
    public void NativeReadbackWithPrimaryArtistAndAliasSuffixPreservesRichProviderSnapshot()
    {
        var observed = DateTimeOffset.UtcNow;
        var provider = MediaSnapshot.Disconnected with
        {
            IsConnected = true,
            SourceId = "cloudmusic",
            Title = "明知故犯",
            Artist = "Max李玄,合作歌手",
            Duration = 166.4,
            Position = 42.0,
            IsPlaying = false,
            TimelineUpdatedAt = observed.AddSeconds(-3)
        };
        var native = provider with
        {
            SourceId = "cloudmusic.exe",
            Title = "明知故犯 (You know that I feel bad)",
            Artist = "Max李玄",
            IsPlaying = true,
            Duration = 0,
            Position = 0
        };
        var merged = NetEaseTransport.MergeReadback(provider, native, observed);
        Assert.IsTrue(merged.IsPlaying);
        Assert.AreEqual(provider.Title, merged.Title);
        Assert.AreEqual(provider.Artist, merged.Artist);
        Assert.AreEqual(166.4, merged.Duration);
        Assert.AreEqual(42.0, merged.Position);
    }

    [TestMethod]
    public async Task PauseSendsTheAbsoluteCommandWithoutConsultingCachedPlaybackState()
    {
        bool sent = false;
        Assert.IsTrue(await NetEaseTransport.SendSystemCommandAsync(false, () =>
        {
            sent = true;
            return Task.FromResult(true);
        }, _ => throw new AssertFailedException("An accepted absolute command should not read the toggle state."),
            () => throw new AssertFailedException("An accepted pause cannot toggle playback."), () => true));
        Assert.IsTrue(sent);
    }

    [TestMethod]
    public async Task RejectedPauseCannotSucceedMerelyBecauseTheSessionReportsPaused()
    {
        Assert.IsFalse(await NetEaseTransport.SendSystemCommandAsync(false, () => Task.FromResult(false),
            target => NetEaseTransport.CanToggleSystemPlayback(target, Status.Paused, false, true),
            () => throw new AssertFailedException("A reported paused session cannot safely toggle to pause."), () => true));
    }

    [DataRow(false, Status.Playing, false, true, true)]
    [DataRow(true, Status.Paused, false, true, true)]
    [DataRow(true, Status.Stopped, false, true, true)]
    [DataRow(false, Status.Playing, true, true, false)]
    [DataRow(false, Status.Playing, false, false, false)]
    [DataRow(false, Status.Changing, false, true, false)]
    [TestMethod]
    public void ToggleFallbackRequiresAnUnambiguousOppositeStateAndNoAbsoluteSupport(bool play, Status status,
        bool absoluteEnabled, bool toggleEnabled, bool allowed) =>
        Assert.AreEqual(allowed, NetEaseTransport.CanToggleSystemPlayback(play, status, absoluteEnabled, toggleEnabled));

    [TestMethod]
    public async Task SelectionChangesBeforeToggleCancelTheRejectedAbsoluteCommandFallback()
    {
        bool selected = true;
        Assert.IsFalse(await NetEaseTransport.SendSystemCommandAsync(false, () => Task.FromResult(false), _ =>
        {
            selected = false;
            return true;
        }, () => throw new AssertFailedException("The selected source changed before fallback dispatch."), () => selected));
    }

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
