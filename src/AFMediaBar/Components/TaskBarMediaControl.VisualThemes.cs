using System.Windows;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private bool _visualThemeSubscribed;
    private void InitializeCapsuleVisualThemes()
    {
        CapsuleGradFlow.AttachPointer(InteractionSurface);
        Loaded += (_, _) =>
        {
            if (!_visualThemeSubscribed) SettingsManager.SettingsChanged += CapsuleVisualTheme_Changed;
            _visualThemeSubscribed = true; UpdateCapsuleVisualTheme();
        };
        Unloaded += (_, _) =>
        {
            if (_visualThemeSubscribed) SettingsManager.SettingsChanged -= CapsuleVisualTheme_Changed;
            _visualThemeSubscribed = false; CapsuleGradFlow.Stop();
        };
    }
    private void CapsuleVisualTheme_Changed(object? sender, SettingsChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(AppSettings.FullPanelPresentation))
            Dispatcher.InvokeAsync(ApplyAppearanceSettings);
    }
    private void UpdateCapsuleVisualTheme()
    {
        if (CapsuleGradFlow is null) return;
        var preferences = SettingsManager.Current.FullPanelPresentation;
        bool eligible = _currentMode == AFMediaBar.Classes.Models.Layout.WindowMode.Taskbar && _isConnected && !SystemParameters.HighContrast;
        CapsuleGradFlow.Opacity = _capsuleField is { } field ? (field.IsLightSurface ? 0.14 : 0.28) : 1;
        CapsuleGradFlow.Configure(eligible ? preferences.VisualTheme : PlayerVisualTheme.Default,
            _snapshot.Artwork is null ? null : GetEffectiveAccentColor(), true, CurrentMotion.UseTransitions && IsVisible,
            preferences.GetMaterial(), UsesFocusPalette);
        UpdateCapsuleThemePlayback();
    }

    private void UpdateCapsuleThemePlayback()
    {
        bool active = CanPresentCapsuleLight && !_isHostVisibilitySuspended && CapsuleRimGlow.VocalFlow > 0;
        CapsuleGradFlow.SetPlayback(active && BelievedPlaying,
            SettingsManager.Current.FullPanelPresentation.MotionIntensityPercent / 100d, active);
    }
}
