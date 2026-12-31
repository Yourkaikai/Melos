using System.Windows.Media;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    // Only the actual taskbar host supplies this. Fullscreen and detached instances
    // use the same control class but retain the user's manual finish.
    private TaskbarSystemStyle? _dockedStyle;
    private Color _systemAccent;
    internal TaskbarSystemStyle? DockedSystemStyle
    {
        get => _dockedStyle;
        set
        {
            if (_dockedStyle == value) return;
            var previous = _dockedStyle;
            _dockedStyle = value;
            // The live glyph renderer also requests this colour. Do the contrast
            // calculation once per Windows change, not on each lyric frame.
            _systemAccent = value?.Progress ?? default;
            if (previous is { } before && value is { } after && IsLoaded && !IsBackgroundPruned &&
                (before.Animations != after.Animations || before.HighContrast != after.HighContrast))
            {
                ReapplyLyricMarquee();
                RefreshLyricHighlightPresentation();
            }
        }
    }
    internal TaskbarSystemStyle? ActiveSystemStyle =>
        DockedSystemStyle.HasValue && _currentMode == WindowMode.Taskbar && !CornerHidesBackground &&
        SettingsManager.Current.TaskbarExperience.UseSystemCapsuleStyle ? DockedSystemStyle : null;

    internal static readonly FontFamily SystemTaskbarFont = new(
        "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI");

    private static SolidCapsuleVisualStyle SystemShell(TaskbarSystemStyle style, bool hover) =>
        new(style.Fill(hover), !style.Dark, style.Edge, style.Edge, style.Edge);

    private void ApplySystemTransport(bool active)
    {
        void SetIcon(System.Windows.Controls.Button button)
        {
            if (button.Content is HiFiTransportIcon icon)
                icon.UseWindowsGlyph = active;
        }

        SetIcon(TaskbarRestPreviousButton);
        SetIcon(TaskbarRestPlayPauseButton);
        SetIcon(TaskbarRestNextButton);
        SetIcon(TaskbarPreviousButton);
        SetIcon(TaskbarPlayPauseButton);
        SetIcon(TaskbarNextButton);
    }

    private void ApplySystemProgress(TaskbarSystemStyle style)
    {
        var color = style.HighContrast ? style.Ink : _systemAccent;
        var ink = style.Ink;
        var track = Color.FromArgb(style.HighContrast ? (byte)0x52 : (byte)0x32, ink.R, ink.G, ink.B);
        SetRailGradient("TaskbarRestProgressBrush", false, color, color, color);
        SetRailGradient("TaskbarRestProgressTrackBrush", false, track, track, track);
        SetRailGradient("TaskbarRestProgressGlowBrush", false, Colors.Transparent, Colors.Transparent);
        SetRailGradient("TaskbarRestProgressTipSheenBrush", false, Colors.Transparent, Colors.Transparent);
    }
}
