using System.Reflection;
using System.Runtime.InteropServices;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Audio;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>只向解码器传入合成数据，不打开设备。 / Exercise the decoder with synthetic buffers and no capture device.</summary>
[TestClass]
public sealed class SpectrumCancellationTests
{
    [TestMethod]
    public void Bug656_ProcessCaptureRequiresSustainedSilenceAndAnActiveSupportedPlayer()
    {
        var track = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true, SourceId = "cloudmusic.exe" };
        static bool Probe(MediaSnapshot? current, long quiet = 2000, bool supported = true, long now = 30000) =>
            AudioMonitorService.ShouldProbeProcess(current, quiet, supported, now, 30000);
        Assert.IsTrue(Probe(track));
        Assert.IsTrue(Probe(track with { SourceId = "QQMusic.exe" }));
        Assert.IsFalse(Probe(track, 1999));
        Assert.IsFalse(Probe(track, supported: false));
        Assert.IsFalse(Probe(track, now: 29999));
        Assert.IsFalse(Probe(track with { IsPlaying = false }));
        Assert.IsFalse(Probe(track with { IsConnected = false }));
        Assert.IsFalse(Probe(track with { SourceId = "chrome.exe" }));
        Assert.IsFalse(Probe(track with { SourceId = "unknown.exe" }));
        Assert.IsFalse(Probe(null));
    }

    [TestMethod]
    public void Bug656_DoesNotGuessBetweenPlayerInstancesOrIncludeBrowsers()
    {
        string[] names = ["cloudmusic", "chrome", "msedge_proxy"];
        uint? Add(uint? found, uint pid, string name) => ApplicationVolumeService.MergePlayerProcess(found, pid, name, names);
        Assert.IsNull(Add(null, 0, "cloudmusic"));
        Assert.IsNull(Add(null, 1, "chrome"));
        Assert.IsNull(Add(null, 1, "msedge_proxy"));
        Assert.IsNull(Add(null, 1, "other"));
        var found = Add(null, 10, "CloudMusic");
        Assert.AreEqual(10u, found);
        Assert.AreEqual(found, Add(found, 10, "cloudmusic"));
        Assert.AreEqual(0u, Add(found, 11, "cloudmusic"));
        Assert.AreEqual(0u, Add(0, 11, "cloudmusic"));
    }

    [DataTestMethod]
    [DataRow(2, false)]
    [DataRow(2, true)]
    [DataRow(6, false)]
    [DataRow(6, true)]
    [DataRow(8, false)]
    [DataRow(8, true)]
    public void Bug222_InvertedChannelPairRemainsAudibleToTheSpectrumOnly(int channels, bool pcm)
    {
        var normal = Read(channels, pcm, 1);
        var opposite = Read(channels, pcm, -1);
        Assert.IsTrue(normal.Peak > 0.5f);
        Assert.IsTrue(opposite.Audible);
        Assert.AreEqual(normal.Peak, opposite.Peak, 0.001);
        Assert.AreEqual(0, opposite.LightRms, 1e-9, "The light meter must still read the original mono mix.");
        Assert.IsTrue(normal.LightRms > 0.10);
        var silent = Read(channels, pcm, -1, 0.000001f);
        Assert.IsFalse(silent.Audible);
        Assert.AreEqual(0f, silent.Peak);
        Assert.AreEqual(0f, Read(channels, pcm, -1, 0.003f).Peak, "The existing spectrum noise gate still applies.");
    }

    [DataTestMethod]
    [DataRow(2, false)]
    [DataRow(2, true)]
    [DataRow(8, false)]
    [DataRow(8, true)]
    public void Bug222_RecentWindowIsIndependentOfPacketLengthAndRingWrap(int channels, bool pcm)
    {
        var whole = Read(channels, pcm, -0.999f);
        var split = Read(channels, pcm, -0.999f, packets: [1, 23, 480, 129, 512, 819, 41]);
        Assert.IsTrue(whole.Peak > 0.5f);
        CollectionAssert.AreEqual(whole.Bands, split.Bands);
        var ordinary = Read(channels, pcm, 0.5f);
        var reference = Read(channels, pcm, 1f, 0.4875f);
        Assert.AreEqual(reference.Peak, ordinary.Peak, 0.001, "In-phase channels keep their average.");
        Assert.AreEqual(0f, Read(channels, pcm, -1, packets: [4000, 480, 256], silentTail: 512).Peak);
    }

    [TestMethod]
    public void Bug222_GradualPolarityDriftDoesNotFlashAtTheRecoveryThreshold()
    {
        float? previous = null;
        for (int step = -80; step <= 80; step++)
        {
            var now = Read(2, false, -1 + step / 1000f, packets: [333, 19, 128, 79]);
            Assert.IsTrue(now.Peak > 0.34f, $"at {step}: {now.Peak}");
            if (previous is { } last) Assert.IsTrue(Math.Abs(now.Peak - last) < 0.06f, $"at {step}: {last} to {now.Peak}");
            previous = now.Peak;
        }
    }

    [TestMethod]
    public void Bug222_PhaseDriftAcrossOppositionDoesNotBlackOutOrJump()
    {
        float? previous = null;
        for (int step = -120; step <= 120; step++)
        {
            var now = Read(2, false, -1, packets: [480, 127, 1, 263], phase: step / 1000f);
            Assert.IsTrue(now.Peak > 0.28f, $"at {step}: {now.Peak}");
            if (previous is { } last) Assert.IsTrue(Math.Abs(now.Peak - last) < 0.06f, $"at {step}: {last} to {now.Peak}");
            previous = now.Peak;
        }
    }

    [DataTestMethod]
    [DataRow(96000)]
    [DataRow(192000)]
    [DataRow(384000)]
    public void Bug1053_CancellationRecoveryKeepsTheSameFrequencyAtHighRates(int rate)
    {
        var normal = Read(2, false, 1, rate: rate);
        var opposite = Read(2, false, -1, rate: rate);
        Assert.AreEqual(normal.Peak, opposite.Peak, .005);
        Assert.AreEqual(Array.IndexOf(normal.Bands, normal.Peak), Array.IndexOf(opposite.Bands, opposite.Peak));
    }

    [TestMethod]
    public void Bug1054_SystemSoundsAndSharedSessionsCannotBecomeApplicationRows()
    {
        uint pid = 110;
        Assert.IsFalse(ApplicationVolumeService.TryClassifySession(0x0889000D, 1, ref pid));
        Assert.IsTrue(ApplicationVolumeService.TryClassifySession(0, 0, ref pid));
        Assert.AreEqual(0u, pid);
    }

    private static (bool Audible, float Peak, double LightRms, float[] Bands) Read(
        int channels, bool pcm, float right, float amplitude = 0.65f, int[]? packets = null, int silentTail = 0, float phase = 0, int rate = 48000)
    {
        const int frames = 5639;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        using var monitor = new AudioMonitorService();
        void Set(string field, object value) => typeof(AudioMonitorService).GetField(field, flags)!.SetValue(monitor, value);
        int step = (pcm ? 2 : 4) * channels;
        Set("_sampleRate", rate);
        Set("_sampleRing", new float[4096 * AudioMonitorService.SpectrumStride(rate)]);
        Set("_channelCount", channels);
        Set("_blockAlign", step);
        Set("_bitsPerSample", pcm ? 16 : 32);
        Set("_formatTag", (ushort)(pcm ? 1 : 3));
        var data = new float[frames * channels];
        for (int i = 0; i < frames - silentTail; i++)
        {
            float angle = 2f * MathF.PI * 10 * i / 512 * 48000 / rate;
            float sample = amplitude * MathF.Sin(angle);
            // Last pair, including the back pair on surround systems.
            data[(i + 1) * channels - 2] = sample;
            data[(i + 1) * channels - 1] = right * (phase == 0 ? sample : amplitude * MathF.Sin(angle + phase));
        }
        Array samples = pcm ? data.Select(x => (short)(x * short.MaxValue)).ToArray() : data;
        var handle = GCHandle.Alloc(samples, GCHandleType.Pinned);
        try
        {
            var decode = typeof(AudioMonitorService).GetMethod("DecodeFrames", flags)!.CreateDelegate<Func<nint, int, bool>>(monitor);
            bool audible = false;
            packets ??= [frames];
            for (int offset = 0, packet = 0; offset < frames; packet++)
            {
                int count = Math.Min(frames - offset, packets[packet % packets.Length]);
                audible |= decode(handle.AddrOfPinnedObject() + offset * step, count);
                offset += count;
            }
            float[] bands = new float[12];
            typeof(AudioMonitorService).GetMethod("CalculateSpectrum", flags)!.Invoke(monitor, [bands, bands.Length]);
            monitor.MeasureMusicEnergy(out var rms, out _);
            return (audible, bands.Max(), rms, bands);
        }
        finally { handle.Free(); }
    }
}
