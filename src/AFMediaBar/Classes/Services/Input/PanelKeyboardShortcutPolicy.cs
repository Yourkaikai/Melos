using System.Windows.Input;

namespace AFMediaBar.Classes.Services;

/// <summary>播放器面板通过键盘快捷键触发的命令。 / Commands invoked by keyboard shortcuts on the player panel.</summary>
public enum PanelKeyboardAction { None, TogglePlayback, PreviousTrack, NextTrack, SeekBack, SeekForward, VolumeDown, VolumeUp, ToggleMute }

/// <summary>Native editors, sliders, lists, and device menus retain their own keys; discrete commands ignore repeat.</summary>
public static class PanelKeyboardShortcutPolicy
{
    public static PanelKeyboardAction Resolve(Key key, ModifierKeys modifiers, bool nativeInput, bool buttonOwnsSpace, bool isRepeat)
    {
        if (nativeInput)
            return PanelKeyboardAction.None;
        if (modifiers == ModifierKeys.Control && !isRepeat)
            return key switch
            {
                Key.Left => PanelKeyboardAction.PreviousTrack,
                Key.Right => PanelKeyboardAction.NextTrack,
                _ => PanelKeyboardAction.None
            };
        if (modifiers != ModifierKeys.None)
            return PanelKeyboardAction.None;

        return key switch
        {
            Key.Space when !buttonOwnsSpace && !isRepeat => PanelKeyboardAction.TogglePlayback,
            Key.M when !isRepeat => PanelKeyboardAction.ToggleMute,
            Key.Left => PanelKeyboardAction.SeekBack,
            Key.Right => PanelKeyboardAction.SeekForward,
            Key.Up => PanelKeyboardAction.VolumeUp,
            Key.Down => PanelKeyboardAction.VolumeDown,
            _ => PanelKeyboardAction.None
        };
    }
}
