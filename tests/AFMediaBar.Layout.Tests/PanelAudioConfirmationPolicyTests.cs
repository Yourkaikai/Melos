using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PanelAudioConfirmationPolicyTests
{
    private static ApplicationVolumeSnapshot Volume(int percent = 50, bool muted = false) =>
        new("player", "Player", percent, muted, true, null);

    [TestMethod]
    public void AWriteReturningFalseCannotProduceASuccessMessage()
    {
        Assert.IsFalse(PanelAudioConfirmationPolicy.VolumeConfirmed(false, "player", 50, Volume()));
        Assert.IsFalse(PanelAudioConfirmationPolicy.MuteConfirmed(false, "player", true, Volume(muted: true)));
    }

    [TestMethod]
    public void AStaleOrDifferentProcessCannotConfirmTheLatestWrite()
    {
        Assert.IsFalse(PanelAudioConfirmationPolicy.VolumeConfirmed(true, "another", 50, Volume()));
        Assert.IsFalse(PanelAudioConfirmationPolicy.VolumeConfirmed(true, "player", 75, Volume()));
        Assert.IsFalse(PanelAudioConfirmationPolicy.MuteConfirmed(true, "player", true, Volume()));
        Assert.IsFalse(PanelAudioConfirmationPolicy.MuteConfirmed(true, "player", false, null));
    }

    [TestMethod]
    public void ConfirmedVolumeAllowsIntegerMixerRoundingAndRequiresUnmutingAboveZero()
    {
        Assert.IsTrue(PanelAudioConfirmationPolicy.VolumeConfirmed(true, "PLAYER", 50, Volume(49)));
        Assert.IsFalse(PanelAudioConfirmationPolicy.VolumeConfirmed(true, "player", 50, Volume(50, true)));
        Assert.IsTrue(PanelAudioConfirmationPolicy.VolumeConfirmed(true, "player", 0, Volume(0, true)));
        Assert.IsTrue(PanelAudioConfirmationPolicy.MuteConfirmed(true, "player", true, Volume(muted: true)));
    }

    [TestMethod]
    public void DeviceMustStillExistAndBeTheReportedDefault()
    {
        var devices = new[] { new AudioDeviceOption("speaker", "speaker", "Speaker", true),
            new AudioDeviceOption("bluetooth", "bluetooth", "Bluetooth", false) };
        Assert.IsTrue(PanelAudioConfirmationPolicy.DeviceConfirmed("SPEAKER", devices));
        Assert.IsFalse(PanelAudioConfirmationPolicy.DeviceConfirmed("bluetooth", devices));
        Assert.IsFalse(PanelAudioConfirmationPolicy.DeviceConfirmed("removed", devices));
        Assert.IsFalse(PanelAudioConfirmationPolicy.DeviceConfirmed("speaker", Array.Empty<AudioDeviceOption>()));
    }
}
