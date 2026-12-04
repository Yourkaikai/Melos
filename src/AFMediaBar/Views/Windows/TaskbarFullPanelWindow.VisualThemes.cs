using System.Windows;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private bool HasActivePlayerPalette => _snapshot.Artwork is not null ||
        PanelPreferences.VisualTheme != PlayerVisualTheme.Default && !PanelPreferences.GetMaterial().FollowArtwork;
    private bool UsesFocusPalette => PanelPreferences.UseFocusPalette && !SystemParameters.HighContrast;

    private void ApplyPlayerVisualTheme()
    {
        if (PanelGradFlow is null) return;
        bool isDefault = PanelPreferences.VisualTheme == PlayerVisualTheme.Default;
        if (ColorFieldOrbCanvas is not null)
            ColorFieldOrbCanvas.Visibility = isDefault ? Visibility.Visible : Visibility.Collapsed;
        PanelGradFlow.Configure(PanelPreferences.VisualTheme, _snapshot.Artwork is null ? null : _coverAccent, false,
            material: PanelPreferences.GetMaterial(), useFocusPalette: UsesFocusPalette);
    }
}
