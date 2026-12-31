using System.Reflection;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>用可识别的合成频带验证任务栏音源隔离。 / Distinguishable synthetic bands verify taskbar audio isolation.</summary>
[TestClass]
public sealed class TaskbarPlayerSpectrumTests
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly MediaSnapshot Playing = MediaSnapshot.Disconnected with
    {
        SourceId = "QQMusic.exe", IsConnected = true, IsPlaying = true
    };

    [TestMethod]
    public void Bug1429_UnsupportedWindowsOrAnUnselectedSourceCannotUseEndpointBands()
    {
        using var output = new AudioMonitorService();
        float[] bands = [1f, 1f, 1f, 1f];
        Assert.IsFalse(output.GetTaskbarSpectrum(Playing, bands));
        CollectionAssert.AreEqual(new float[4], bands);
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => output.GetTaskbarSpectrum(Playing, []));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() =>
            output.GetTaskbarSpectrum(Playing, new float[SpectrumComponentSettings.MaximumBandCount + 1]));
        Assert.IsTrue(AudioCapturePump.IsFresh(4, 215), "At 5 Hz the sample from the preceding request is already 200 ms old.");
        Assert.IsFalse(AudioCapturePump.IsFresh(4, 300));
    }

    [TestMethod]
    public void Bug1429_MultipleTaskbarsPauseChangePlayerSleepAndResumeWithoutStaleFrames()
    {
        // Use the real dispatcher-facing path and pump. Replace only the sample provider.
        const string cloud = "cloudmusic.exe";
        var info = new AudioProcessInfoService();
        var volumes = new ApplicationVolumeService(new MediaSourceProcessResolver(), new ApplicationIconService(info), info);
        using var output = new AudioMonitorService();
        using var player = AudioMonitorService.CreatePlayerOnly(volumes);
        var type = typeof(AudioMonitorService);
        var source = type.GetField("_playerSource", Fields)!;
        var pumpField = type.GetField("_pump", Fields)!;
        ((AudioCapturePump)pumpField.GetValue(player)!).Dispose();
        int resets = 0;
        var synth = new AudioCapturePump((slot, frame) =>
        {
            frame.Bands.AsSpan(0, slot).Fill(source.GetValue(player) as string == cloud ? 0.75f : 0.25f);
            frame.Available = true;
        }, () => Interlocked.Increment(ref resets), 3000);
        pumpField.SetValue(player, synth);
        type.GetField("_taskbarPlayer", Fields)!.SetValue(output, player);

        float[] bands = new float[4];
        void Read(MediaSnapshot current, float expected)
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => output.GetTaskbarSpectrum(current, bands), 2500));
            Assert.IsTrue(bands.All(band => band == expected));
        }
        void Empty(MediaSnapshot? current)
        {
            Array.Fill(bands, 1f);
            Assert.IsFalse(output.GetTaskbarSpectrum(current, bands));
            Assert.IsTrue(bands.All(band => band == 0));
        }

        Read(Playing, .25f);
        bands = new float[5];
        Read(Playing, .25f);
        Assert.AreEqual(0, Volatile.Read(ref resets));
        var next = Playing with { SourceId = cloud };
        Empty(next);
        Read(next, .75f);
        Assert.AreEqual(1, Volatile.Read(ref resets));
        Empty(next with { IsPlaying = false });
        Empty(next with { SourceId = "chrome.exe" });
        Empty(MediaSnapshot.Disconnected);
        Empty(null);
        Assert.IsNull(source.GetValue(player));
        Empty(next);
        Read(next, .75f);
        output.Prune(MemoryPruneLevel.DisplayOff);
        Empty(next);
        output.Prune(MemoryPruneLevel.None);
        Empty(Playing);
        Read(Playing, .25f);
        output.ResetAfterEnvironmentChange();
        Empty(Playing);
        Read(Playing, .25f);
        output.Dispose();
        Empty(Playing);
        Assert.AreEqual(true, type.GetField("_disposed", Fields)!.GetValue(player));
    }
}
