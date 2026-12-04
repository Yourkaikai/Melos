using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Windows.Input;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PanelKeyboardShortcutPolicyTests
{
    [TestMethod]
    public void TextDeviceListAndSliderInputRetainEveryNativeShortcut()
    {
        foreach (var key in new[] { Key.Left, Key.Right, Key.Up, Key.Down, Key.M, Key.Space })
        foreach (var modifiers in new[] { ModifierKeys.None, ModifierKeys.Control, ModifierKeys.Alt })
            Assert.AreEqual(PanelKeyboardAction.None, PanelKeyboardShortcutPolicy.Resolve(key, modifiers, true, false, false));
    }

    [TestMethod]
    public void ButtonsKeepSpaceSoFocusedControlsAreNotActivatedTwice()
    {
        Assert.AreEqual(PanelKeyboardAction.None, PanelKeyboardShortcutPolicy.Resolve(Key.Space, ModifierKeys.None, false, true, false));
        Assert.AreEqual(PanelKeyboardAction.TogglePlayback, PanelKeyboardShortcutPolicy.Resolve(Key.Space, ModifierKeys.None, false, false, false));
    }

    [TestMethod]
    public void DiscreteTransportAndMuteDoNotRepeatButAdjustmentKeysDo()
    {
        Assert.AreEqual(PanelKeyboardAction.None, PanelKeyboardShortcutPolicy.Resolve(Key.Space, ModifierKeys.None, false, false, true));
        Assert.AreEqual(PanelKeyboardAction.None, PanelKeyboardShortcutPolicy.Resolve(Key.M, ModifierKeys.None, false, false, true));
        Assert.AreEqual(PanelKeyboardAction.None, PanelKeyboardShortcutPolicy.Resolve(Key.Right, ModifierKeys.Control, false, false, true));
        Assert.AreEqual(PanelKeyboardAction.SeekForward, PanelKeyboardShortcutPolicy.Resolve(Key.Right, ModifierKeys.None, false, false, true));
        Assert.AreEqual(PanelKeyboardAction.VolumeDown, PanelKeyboardShortcutPolicy.Resolve(Key.Down, ModifierKeys.None, false, false, true));
    }

    [TestMethod]
    public void TrackCommandsUseOnlyControlArrowsAndOtherModifiersAreIgnored()
    {
        Assert.AreEqual(PanelKeyboardAction.PreviousTrack, PanelKeyboardShortcutPolicy.Resolve(Key.Left, ModifierKeys.Control, false, false, false));
        Assert.AreEqual(PanelKeyboardAction.NextTrack, PanelKeyboardShortcutPolicy.Resolve(Key.Right, ModifierKeys.Control, false, false, false));
        Assert.AreEqual(PanelKeyboardAction.None, PanelKeyboardShortcutPolicy.Resolve(Key.Left, ModifierKeys.Control | ModifierKeys.Shift, false, false, false));
        Assert.AreEqual(PanelKeyboardAction.None, PanelKeyboardShortcutPolicy.Resolve(Key.Up, ModifierKeys.Alt, false, false, false));
    }
}
