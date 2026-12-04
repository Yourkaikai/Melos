using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class QQMusicClientFavoriteTests
{
    [DataTestMethod]
    [DataRow("Offline", "entoy/shaltt", "Offline - entoy / shaltt   ", true)]
    [DataRow("Live - Disc 1", "A - B", "Live - Disc 1 - A - B", true)]
    [DataRow("Offline", "entoy", "Offline - entoy / shaltt", false)]
    [DataRow("Offline", "entoy / shaltt", "Empty - entoy / shaltt", false)]
    [DataRow("Offline", "", "Offline - ", false)]
    public void CurrentRecordingMustAgreeBeforeSendingTheClientCommand(
        string title, string artist, string caption, bool matches)
    {
        var snapshot = MediaSnapshot.Disconnected with { Title = title, Artist = artist };
        Assert.AreEqual(matches, QQMusicClientFavorite.MatchesCaption(snapshot, caption));
    }

    [TestMethod]
    public void DialogButtonOnScaledSecondaryMonitorMapsIntoItsOwnClient()
    {
        var root = new System.Drawing.Rectangle(-2679, 1393, 805, 396);
        var confirm = new System.Drawing.Rectangle(-2234, 1696, 151, 49);
        var cancel = new System.Drawing.Rectangle(-2068, 1696, 151, 49);
        Assert.IsTrue(QQMusicRemovalConfirmation.TryGetClientPoint(root, confirm, cancel, 460, 226, out var point));
        Assert.AreEqual(297, point.X);
        Assert.AreEqual(187, point.Y);
    }

    [TestMethod]
    public void DialogButtonMappingRejectsOverlapClippingAndInconsistentClientScale()
    {
        var root = new System.Drawing.Rectangle(0, 0, 805, 396);
        var confirm = new System.Drawing.Rectangle(445, 303, 151, 49);
        var cancel = new System.Drawing.Rectangle(611, 303, 151, 49);
        Assert.IsFalse(QQMusicRemovalConfirmation.TryGetClientPoint(root, confirm, confirm, 805, 396, out _));
        Assert.IsFalse(QQMusicRemovalConfirmation.TryGetClientPoint(root, confirm, cancel, 460, 396, out _));
        Assert.IsFalse(QQMusicRemovalConfirmation.TryGetClientPoint(root, confirm,
            new(780, 303, 151, 49), 805, 396, out _));
    }
}
