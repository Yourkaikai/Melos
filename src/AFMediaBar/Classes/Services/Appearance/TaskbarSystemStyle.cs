using System.Runtime.InteropServices;
using System.Windows.Media;
using Windows.UI.ViewManagement;

namespace AFMediaBar.Classes.Services;

// The system taskbar and the application can use opposite themes or different accents.
// Read Windows once per settings notification, never from a playback/animation callback.
internal readonly record struct TaskbarSystemStyle(
    WindowsThemeDetector.ThemeMode Theme, Color Accent, bool Transparency, bool Animations, bool HighContrast)
{
    internal static TaskbarSystemStyle Read(UISettings? settings)
    {
        bool transparent = false;
        var accent = SystemParameters.WindowGlassColor;
        try
        {
            if (settings is not null)
            {
                var raw = settings.GetColorValue(UIColorType.Accent);
                if (raw.A > 0) accent = Color.FromRgb(raw.R, raw.G, raw.B);
                transparent = settings.AdvancedEffectsEnabled;
            }
        }
        catch (Exception error) when (Unavailable(error))
        {
            // Without an effects signal use the opaque Windows surface.
        }
        return new(WindowsThemeDetector.ReadTaskbarTheme(), accent, transparent,
            SystemParameters.ClientAreaAnimation, SystemParameters.HighContrast);
    }

    internal static bool Unavailable(Exception error) => error is COMException or UnauthorizedAccessException
        or TypeLoadException or PlatformNotSupportedException or InvalidOperationException;

    internal bool Dark => Theme == WindowsThemeDetector.ThemeMode.Dark;
    internal Color Ink => HighContrast ? SystemColors.WindowTextColor : Dark ? Colors.White : CapsuleContrastPolicy.DarkText;
    internal Color Edge => HighContrast ? Ink : Dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(25, 0, 0, 0);
    internal Color Fill(bool hover)
    {
        if (HighContrast) return SystemColors.WindowColor;
        byte tone = Dark ? hover ? (byte)59 : (byte)46 : hover ? (byte)244 : (byte)252;
        return Color.FromArgb(Transparency ? (byte)216 : (byte)255, tone, tone, tone);
    }

    internal Color Progress
    {
        get
        {
            if (HighContrast) return Ink;
            var accent = AccentColorPolicy.Build(Accent, Dark, false).Accent;
            // Preserve the hue while keeping the thin indicator readable even on
            // an opposite-colour desktop seen through a translucent hovered shell.
            var background = CapsuleContrastPolicy.Composite(Fill(true), Dark ? Colors.White : Colors.Black);
            for (int step = 0; step < 10; step++)
            {
                var color = CapsuleContrastPolicy.Composite(Ink, accent, step / 10d);
                if (PanelArtworkPalettePolicy.ContrastRatio(color, background) >= 3) return color;
            }
            return Ink;
        }
    }
}
