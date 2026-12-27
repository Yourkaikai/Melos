using System.Windows;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

public partial class TaskBarMediaControl
{
    private bool _visualThemeSubscribed;
    internal void ReleaseCapsuleResources() => CapsuleGradFlow.ReleaseResources();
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
        else if (e.PropertyName == nameof(AppSettings.TaskbarExperience))
            Dispatcher.InvokeAsync(UpdateCapsuleVisualTheme);
    }

    /// <summary>
    /// 解析胶囊背景着色器实际应启用的视觉主题；纯色、磨砂、默认、关闭边光或高对比度时一律降为 <see cref="PlayerVisualTheme.Default"/> 以彻底折叠着色器表面。
    /// Resolves the effective shader theme for the capsule GradFlow surface, collapsing to <see cref="PlayerVisualTheme.Default"/> whenever solid/frosted/default theme, disabled rim light, or high contrast applies.
    /// </summary>
    internal static PlayerVisualTheme ResolveCapsuleShaderTheme(
        PlayerVisualTheme visualTheme,
        CapsuleBackgroundMode backgroundMode,
        bool rimLightEnabled,
        bool isConnected,
        bool isTaskbarMode,
        bool highContrast)
    {
        if (!isTaskbarMode ||
            !isConnected ||
            highContrast ||
            !rimLightEnabled ||
            backgroundMode is CapsuleBackgroundMode.SolidColor or CapsuleBackgroundMode.FrostedGlass ||
            visualTheme is PlayerVisualTheme.Default or PlayerVisualTheme.SolidColor ||
            !GradFlowEffect.SupportsShader(visualTheme))
        {
            return PlayerVisualTheme.Default;
        }

        return visualTheme;
    }

    private void UpdateCapsuleVisualTheme()
    {
        if (CapsuleGradFlow is null) return;
        var preferences = SettingsManager.Current.FullPanelPresentation;
        var experience = SurfaceExperience.Normalize();
        var effectiveTheme = ResolveCapsuleShaderTheme(
            preferences.VisualTheme,
            experience.CapsuleBackgroundMode,
            experience.CapsuleRimLightEnabled,
            _isConnected,
            _currentMode == AFMediaBar.Classes.Models.Layout.WindowMode.Taskbar,
            SystemParameters.HighContrast);
        CapsuleGradFlow.Opacity = _capsuleField is { } field ? (field.IsLightSurface ? 0.14 : 0.28) : 0;
        if (_capsuleField is null) effectiveTheme = PlayerVisualTheme.Default;
        CapsuleGradFlow.Configure(effectiveTheme,
            _snapshot.Artwork is null ? null : GetEffectiveAccentColor(), true, CurrentMotion.UseTransitions && IsVisible,
            preferences.GetMaterial(), UsesFocusPalette);
        UpdateCapsuleThemePlayback();
    }

    private void UpdateCapsuleThemePlayback()
    {
        bool active = CanPresentCapsuleLight &&
            !_isHostVisibilitySuspended &&
            CapsuleRimGlow.VocalFlow > 0 &&
            GradFlowEffect.SupportsShader(CapsuleGradFlow.Theme);
        CapsuleGradFlow.SetPlayback(active && BelievedPlaying,
            SettingsManager.Current.FullPanelPresentation.MotionIntensityPercent / 100d, active);
    }
}
