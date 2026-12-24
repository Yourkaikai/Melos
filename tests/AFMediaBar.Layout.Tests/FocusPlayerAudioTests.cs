using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>专注动效必须绑定当前音频会话。 / Verifies that Focus motion stays isolated from the system mix.</summary>
[TestClass]
public sealed class FocusPlayerAudioTests
{
    [TestMethod]
    public void OnlySupportedPlayersWithAnUnambiguousNativeOwnerAreEligible()
    {
        Assert.IsTrue(AudioMonitorService.CanFollowPlayer("Tencent.QQMusic"));
        Assert.IsTrue(AudioMonitorService.CanFollowPlayer("cloudmusic.exe"));
        Assert.IsFalse(AudioMonitorService.CanFollowPlayer("chrome.exe"));
        Assert.IsFalse(AudioMonitorService.CanFollowPlayer("other-player.exe"));
        Assert.IsFalse(AudioMonitorService.CanFollowPlayer(null));

        string[] owners = ["QQMusic", "chrome", "msedge_proxy"];
        uint? Match(uint? found, uint pid, string name) =>
            ApplicationVolumeService.MergePlayerProcess(found, pid, name, owners);
        Assert.IsNull(Match(null, 1, "chrome"));
        Assert.IsNull(Match(null, 2, "msedge_proxy"));
        var player = Match(null, 3, "QQMusic");
        Assert.AreEqual(3u, player);
        Assert.AreEqual(player, Match(player, 4, "other-player"));
        Assert.AreEqual(0u, Match(player, 5, "QQMusic"));
    }

    [TestMethod]
    public void FocusCannotFallBackToAnEndpointMonitorOrReplayAStalePulse()
    {
        using var endpoint = new AudioMonitorService();
        var meter = new FocusMusicMeter();
        Assert.IsTrue(meter.Advance(1, 1000, true, new(.10, .09, 0, 0)).Kick > 0);
        Assert.IsFalse(endpoint.GetPlayerMusicBands("Tencent.QQMusic", out var sample));
        Assert.AreEqual(default(MusicBandSample), sample);
        Assert.AreEqual(default(FocusPulse), meter.Read(endpoint, 1, "Tencent.QQMusic"));

        var info = new AudioProcessInfoService();
        var volumes = new ApplicationVolumeService(new MediaSourceProcessResolver(), new ApplicationIconService(info), info);
        using var isolated = AudioMonitorService.CreatePlayerOnly(volumes);
        Assert.AreEqual(default(FocusPulse), meter.Read(isolated, 2, "chrome.exe"));
        isolated.Dispose();
        Assert.AreEqual(default(FocusPulse), meter.Read(isolated, 3, "Tencent.QQMusic"));
    }

    [TestMethod]
    public void Bug717_TaskbarSpectrumClearsPreviousBandsAndNeverUsesAnEndpointForPlayback()
    {
        var info = new AudioProcessInfoService();
        var volumes = new ApplicationVolumeService(new MediaSourceProcessResolver(), new ApplicationIconService(info), info);
        using var player = AudioMonitorService.CreatePlayerOnly(volumes);
        using var endpoint = new AudioMonitorService();
        var song = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, SourceId = "Spotify.exe" };
        static void ExpectSilence(AudioMonitorService audio, MediaSnapshot? snapshot)
        {
            float[] bands = [.2f, .8f, .1f, .9f, .5f];
            Assert.IsFalse(audio.GetPlayerSpectrum(snapshot, bands));
            Assert.IsTrue(bands.All(value => value == 0));
        }
        ExpectSilence(endpoint, song);
        ExpectSilence(player, null);
        ExpectSilence(player, song with { IsPlaying = false });
        ExpectSilence(player, song with { IsConnected = false });
        ExpectSilence(player, song with { SourceId = "chrome.exe" });
        ExpectSilence(player, song with { SourceId = "other-player.exe" });
        Assert.IsTrue(AudioMonitorService.CanFollowPlayer(song.SourceId));
        Assert.IsTrue(AudioMonitorService.CanFollowPlayer("cloudmusic"));
    }

    [TestMethod]
    public void APlayerSwitchDiscardsThePreviousCaptureEvenIfTheDriverIsStillBusy()
    {
        int entered = 0, complete = 0, releases = 0;
        using var pump = new AudioCapturePump((_, frame) =>
        {
            int request = Interlocked.Increment(ref entered);
            if (request == 1) SpinWait.SpinUntil(() => Volatile.Read(ref complete) > 0, 2000);
            frame.Sample = new MusicBandSample(request == 1 ? .9 : .1, 0, 0, 0);
            frame.Available = true;
        }, () => Interlocked.Increment(ref releases), 3000);

        bool Read(out MusicBandSample sample) => pump.Read(AudioCapturePump.Music, [], out sample);
        Assert.IsFalse(Read(out _));
        Assert.IsTrue(SpinWait.SpinUntil(() => Volatile.Read(ref entered) == 1, 2000));
        pump.Reset();
        Assert.IsFalse(Read(out _));
        Volatile.Write(ref complete, 1);
        MusicBandSample received = default;
        Assert.IsTrue(SpinWait.SpinUntil(() => Read(out received), 2000));
        Assert.AreEqual(.1, received.Rms);
        Assert.AreEqual(1, Volatile.Read(ref releases));
    }

    [TestMethod]
    public void PcmQuantizationNoiseDoesNotMakeASilentPlayerDance()
    {
        var meter = new FocusMusicMeter();
        var noise = new MusicBandSample(.000012, .000003, .000007, .000009);
        for (int i = 0; i < 125; i++)
            Assert.AreEqual(default(FocusPulse), meter.Advance(1, i * 33, true, noise));
    }
}
