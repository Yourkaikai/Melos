using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Windows.Media;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public class SystemPlaybackModePolicyTests
{
    [TestMethod]
    public void ShuffleOnlySessionRetainsItsFixedRepeatSetting()
    {
        Assert.AreEqual(MediaRepeatMode.One, SystemPlaybackModePolicy.From(MediaPlaybackAutoRepeatMode.Track, false));
        Assert.AreEqual(MediaRepeatMode.ShuffleOne, SystemPlaybackModePolicy.Next(MediaRepeatMode.One, false, true));
        Assert.AreEqual(MediaRepeatMode.One, SystemPlaybackModePolicy.Next(MediaRepeatMode.ShuffleOne, false, true));
        Assert.AreEqual(MediaRepeatMode.Off, SystemPlaybackModePolicy.From(null, false));
        Assert.AreEqual(MediaRepeatMode.Unavailable, SystemPlaybackModePolicy.From(null, null));
    }

    [TestMethod]
    public void RepeatOnlySessionPreservesShuffleEvenWhenShuffleCannotBeChanged()
    {
        var mode = SystemPlaybackModePolicy.From(MediaPlaybackAutoRepeatMode.None, true);
        Assert.AreEqual(MediaRepeatMode.ShuffleAll, SystemPlaybackModePolicy.Next(mode, true, false));
        Assert.AreEqual(MediaRepeatMode.Shuffle, SystemPlaybackModePolicy.Next(MediaRepeatMode.ShuffleOne, true, false));
        Assert.AreEqual(mode, SystemPlaybackModePolicy.Next(mode, false, false));
    }
}
