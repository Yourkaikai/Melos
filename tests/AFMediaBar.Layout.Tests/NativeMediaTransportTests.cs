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

    [TestMethod, TestCategory("BUG-1414")]
    public async Task Bug1414_DirectFallbackCannotTreatAStaleStateAsAccepted()
    {
        var commands = new List<string>();
        Task<bool> Run(string request, Status state, bool toggle, bool accepted, bool selected = true) =>
            NativeMediaTransport.SendRetainedActionAsync(request, state, !toggle, !toggle, toggle, () => selected,
                command => { commands.Add(command); return Task.FromResult(accepted); });
        Assert.IsFalse(await Run("pause", Status.Paused, true, false));
        Assert.IsFalse(await Run("play", Status.Playing, true, false));
        Assert.IsFalse(await Run("pause", Status.Changing, true, false));
        Assert.IsFalse(await Run("play", Status.Closed, true, false));
        Assert.IsTrue(await Run("pause", Status.Playing, true, true));
        Assert.IsTrue(await Run("play", Status.Paused, true, true));
        Assert.IsTrue(await Run("toggle", Status.Playing, false, true));
        Assert.IsTrue(await Run("toggle", Status.Paused, false, true));
        Assert.IsTrue(await Run("pause", Status.Playing, false, true));
        Assert.IsFalse(await Run("pause", Status.Playing, true, true, selected: false));
        CollectionAssert.AreEqual(new[] { "pause", "play", "pause", "play", "toggle", "toggle", "pause", "play", "pause" },
            commands, "Never retry an unaccepted absolute command with a blind toggle");
        var file = Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Media/NativeMediaTransport.cs");
        var branch = File.ReadAllText(file).Split("Task<bool> SendDirectAsync(")[1]
            .Split("private static Task<bool> SendRetainedAsync(")[0];
        StringAssert.Contains(branch, "SendRetainedAsync(name, session, send, Current)");
    }

    [TestMethod, TestCategory("BUG-1414")]
    public void Bug1414_MultipleSessionsKeepTheSelectedHandleAndRespectItsControls()
    {
        var selected = new { State = Status.Playing, CanPause = false, CanToggle = true };
        var other = new { State = Status.Paused, CanPause = true, CanToggle = false };
        var target = NativeMediaTransport.SelectTarget([other, selected], selected);
        Assert.AreSame(selected, target);
        string Action(string name) => NativeMediaTransport.ResolveAction(name, target!.State,
            false, target.CanPause, target.CanToggle);
        Assert.AreEqual("toggle", Action("pause"));
        Assert.AreEqual("play", Action("play"));
        Assert.AreEqual("next", Action("next"));
        Assert.IsNull(NativeMediaTransport.SelectTarget([other, selected], null));
        Assert.IsTrue(NativeMediaTransport.AtFreshPlaybackTarget("pause", Status.Paused));
        Assert.IsTrue(NativeMediaTransport.AtFreshPlaybackTarget("play", Status.Playing));
        Assert.IsFalse(NativeMediaTransport.AtFreshPlaybackTarget("pause", Status.Playing));

        // WinRT Session is sealed. The ambiguous branch must take the same
        // action-selection path, without trying a second session for readback.
        var file = Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Classes/Services/Media/NativeMediaTransport.cs");
        var branch = File.ReadAllText(file).Split("if (!apple && matches.Length > 1)")[1]
            .Split("var sent = await SendAndReadBackWithStatusAsync")[0];
        StringAssert.Contains(branch, "SendRetainedAsync(name, session, send, Current)");
        Assert.IsFalse(branch.Contains("send(session)", StringComparison.Ordinal));
    }
}
