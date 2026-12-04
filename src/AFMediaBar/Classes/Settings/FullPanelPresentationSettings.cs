using AFMediaBar.Classes.Services;

namespace AFMediaBar.Classes.Settings;

/// <summary>播放器可选的视觉主题。 / Available visual themes for the player.</summary>
public enum PlayerVisualTheme { Default = 0, Caustics = 1, Aurora = 2 }

/// <summary>无歌词与间奏旋律舞台风格。 / Visual style for the no-lyrics and instrumental interlude melody stage.</summary>
public enum PanelMelodyStyle
{
    Auto = 0,
    VelvetFilaments = 1,
    // 2 was previously FlutedGlass (retired); keeping FrostedCadence = 3 preserves existing persisted settings.
    FrostedCadence = 3
}

/// <summary>Personal presentation choices for the expanded player. Defaults preserve existing layouts.</summary>
public readonly record struct FullPanelPresentationSettings
{
    public FullPanelPresentationSettings() { }

    // Kept for older serialized presentation settings.
    public double CoverRevolutionSeconds { get; init; } = 20;
    public int MotionIntensityPercent { get; init; } = 100;
    public PlayerVisualTheme VisualTheme { get; init; } = PlayerVisualTheme.Default;
    public bool UseFocusPalette { get; init; }
    public PanelMelodyStyle MelodyStyle { get; init; } = PanelMelodyStyle.Auto;
    public GradFlowMaterialSettings CausticsMaterial { get; init; } = GradFlowMaterialSettings.Caustics;
    public GradFlowMaterialSettings AuroraMaterial { get; init; } = GradFlowMaterialSettings.Aurora;
    public GradFlowMaterialSettings GetMaterial() => VisualTheme == PlayerVisualTheme.Caustics ? CausticsMaterial : AuroraMaterial;
    public FullPanelPresentationSettings WithMaterial(GradFlowMaterialSettings material) => VisualTheme == PlayerVisualTheme.Caustics
        ? this with { CausticsMaterial = material.Normalize() } : this with { AuroraMaterial = material.Normalize() };
    public bool Compact { get; init; }
    public bool StayOpen { get; init; }
    public bool SquareSleeve { get; init; }
    public bool LyricsVisible { get; init; } = true;

    public static FullPanelPresentationSettings Default { get; } = new();

    internal static int NormalizeIntensity(int percent) =>
        (int)(Math.Round(Math.Clamp(percent, 0, 100) / 10d) * 10);

    public FullPanelPresentationSettings Normalize() => this with
    {
        CausticsMaterial = CausticsMaterial.Normalize(),
        AuroraMaterial = AuroraMaterial.Normalize(),
        VisualTheme = Enum.IsDefined(VisualTheme) ? VisualTheme : PlayerVisualTheme.Default,
        MelodyStyle = Enum.IsDefined(MelodyStyle) ? MelodyStyle : PanelMelodyStyle.Auto,
        CoverRevolutionSeconds = double.IsFinite(CoverRevolutionSeconds)
            ? Math.Clamp(Math.Round(CoverRevolutionSeconds), 12, 60) : Default.CoverRevolutionSeconds,
        MotionIntensityPercent = NormalizeIntensity(MotionIntensityPercent)
    };
}

/// <summary>Applies personal motion preferences without overriding the system's accessibility choices.</summary>
public static class FullPanelPresentationPolicy
{
    public static MotionProfile ResolveMotion(MotionProfile system, FullPanelPresentationSettings preferences)
    {
        double strength = FullPanelPresentationSettings.NormalizeIntensity(preferences.MotionIntensityPercent) / 100d;
        if (strength <= 0 || system.Mode == MotionMode.Instant)
            return system with
            {
                Mode = MotionMode.Instant,
                UseContinuousMotion = false,
                UseDecorativeEffects = false,
                FastDuration = TimeSpan.Zero,
                StandardDuration = TimeSpan.Zero,
                PanelDuration = TimeSpan.Zero,
                PositionDuration = TimeSpan.Zero,
                ExitDuration = TimeSpan.Zero
            };

        // A light setting keeps responsive state feedback but stops decorative looping motion.
        return strength < 0.4 ? system with
        {
            Mode = MotionMode.Reduced,
            UseContinuousMotion = false,
            UseDecorativeEffects = false
        } : system;
    }
}
