using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicSeekConfirmationTests
{
    private static readonly DateTimeOffset Dispatch = DateTimeOffset.UnixEpoch.AddMinutes(1);

    [TestMethod]
    public void NativeClockProvidesTheOriginWhenTheSmtcWrapperStillReportsAnOlderPosition()
    {
        var previousUpdate = Dispatch.AddMilliseconds(-500);
        var projected = QQMusicSeekConfirmation.Project(138, previousUpdate, Dispatch, true, 272);

        Assert.AreEqual(147.5, QQMusicSeekConfirmation.ResolveOrigin(projected, 147));
        Assert.AreEqual(147.75, QQMusicSeekConfirmation.ResolveOrigin(147.75, 147));
    }

    [TestMethod]
    public void NaturalPlaybackWithinTheTargetToleranceDoesNotConfirmASeek()
    {
        Assert.IsFalse(QQMusicSeekConfirmation.IsConfirmed(147.3, 148.3, 272, true,
            Dispatch, Dispatch.AddMilliseconds(-100), 148.3, Dispatch.AddSeconds(1)));
    }

    [TestMethod]
    public void PlayingReadbackUsesItsOwnTimestamp()
    {
        Assert.IsTrue(QQMusicSeekConfirmation.IsConfirmed(147.3, 152, 272, true,
            Dispatch, Dispatch.AddMilliseconds(-100), 154.4, Dispatch.AddSeconds(2.4)));
    }

    [TestMethod]
    public void MatchingPositionFromBeforeDispatchDoesNotConfirmASeek()
    {
        Assert.IsFalse(QQMusicSeekConfirmation.IsConfirmed(147.3, 152, 272, true,
            Dispatch, Dispatch.AddSeconds(-3), 152, Dispatch.AddSeconds(-1)));
    }

    [TestMethod]
    public void PausedReadbackDoesNotProjectPastTheRequestedPoint()
    {
        Assert.IsTrue(QQMusicSeekConfirmation.IsConfirmed(147.3, 122, 272, false,
            Dispatch, Dispatch.AddMilliseconds(-100), 122.5, Dispatch.AddSeconds(2.4)));
    }

    [TestMethod]
    public void LongRecordingsAllowTheNearestNativePixelWithoutConfirmingNaturalPlayback()
    {
        var previous = Dispatch.AddMilliseconds(-100);
        var readback = Dispatch.AddSeconds(1);
        Assert.IsTrue(QQMusicSeekConfirmation.IsConfirmed(1440, 1500, 3600, true,
            Dispatch, previous, 1504.2, readback, sliderSteps: 500));
        Assert.IsFalse(QQMusicSeekConfirmation.IsConfirmed(1440, 1443, 3600, true,
            Dispatch, previous, 1441, readback, sliderSteps: 500));
    }
}
