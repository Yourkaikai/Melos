using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Status = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class NativeMediaTransportTests
{
    [TestMethod]
    public void AmbiguousTabsUseOnlyTheOriginalTargetAndDisappearedTabsHaveNoFallback()
    {
        var held = new object();
        var fresh = new object();
        Assert.AreSame(fresh, NativeMediaTransport.SelectTarget([fresh], held));
        Assert.AreSame(held, NativeMediaTransport.SelectTarget([new object(), fresh], held));
        Assert.IsNull(NativeMediaTransport.SelectTarget([fresh, new object()], null));
        Assert.IsNull(NativeMediaTransport.SelectTarget([], held));
    }

    [TestMethod]
    public void ExplicitCommandsUseToggleOnlyForAToggleOnlyPlayerInTheOppositeStableState()
    {
        Assert.AreEqual("play", NativeMediaTransport.ResolveAction("play", Status.Paused, true, false, true));
        Assert.AreEqual("toggle", NativeMediaTransport.ResolveAction("play", Status.Paused, false, false, true));
        Assert.AreEqual("toggle", NativeMediaTransport.ResolveAction("pause", Status.Playing, false, false, true));
        Assert.AreEqual("pause", NativeMediaTransport.ResolveAction("pause", Status.Paused, false, false, true));
        Assert.AreEqual("play", NativeMediaTransport.ResolveAction("play", Status.Changing, false, false, true));
        Assert.AreEqual("next", NativeMediaTransport.ResolveAction("next", Status.Playing, true, true, true));
        Assert.AreEqual("previous", NativeMediaTransport.ResolveAction("previous", Status.Playing, true, true, true));
    }
}
