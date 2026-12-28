using AFMediaBar.Classes.Services;

namespace AFMediaBar.Classes.Settings;

/// <summary>播放器可选的视觉主题。 / Available visual themes for the player.</summary>
public enum PlayerVisualTheme { Default = 0, Caustics = 1, Aurora = 2, SolidColor = 3 }

/// <summary>无歌词与间奏旋律舞台风格。 / Visual style for the no-lyrics and instrumental interlude melody stage.</summary>
public enum PanelMelodyStyle
{
    Auto = 0,
    VelvetFilaments = 1,
    // 2 was previously FlutedGlass (retired); keeping FrostedCadence = 3 preserves existing persisted settings.
    FrostedCadence = 3,
    Dots = 4,
    Off = 5
}

/// <summary>Personal presentation choices for the expanded player. Defaults preserve existing layouts.</summary>
public readonly record struct FullPanelPresentationSettings
{
    public FullPanelPresentationSettings() { }

    // Kept for older serialized presentation settings.
    public double CoverRevolutionSeconds { get; init; } = 34;
    public int MotionIntensityPercent { get; init; } = 100;
    public PlayerVisualTheme VisualTheme { get; init; } = PlayerVisualTheme.Default;
    public bool UseFocusPalette { get; init; }
    public PanelMelodyStyle MelodyStyle { get; init; } = PanelMelodyStyle.Auto;
    public PanelMelodyStyle InterludeStyle { get; init; } = PanelMelodyStyle.Dots;
    public bool DotsInLyricLine { get; init; } = true;
    public GradFlowMaterialSettings CausticsMaterial { get; init; } = GradFlowMaterialSettings.Caustics;
    public GradFlowMaterialSettings AuroraMaterial { get; init; } = GradFlowMaterialSettings.Aurora;
    internal bool HasShaderMaterial => VisualTheme is PlayerVisualTheme.Caustics or PlayerVisualTheme.Aurora;

    public GradFlowMaterialSettings GetMaterial() => VisualTheme == PlayerVisualTheme.Caustics ? CausticsMaterial : AuroraMaterial;
    public FullPanelPresentationSettings WithMaterial(GradFlowMaterialSettings material) => VisualTheme == PlayerVisualTheme.Caustics
        ? this with { CausticsMaterial = material.Normalize(GradFlowMaterialSettings.Caustics) } : this with { AuroraMaterial = material.Normalize() };
    public bool Compact { get; init; }
    public bool StayOpen { get; init; }
    public bool SquareSleeve { get; init; }
    public bool LyricsVisible { get; init; } = true;
    /// <summary>是否在展开卡片中隐藏专辑封面，呈现更简洁的纯歌词播放卡片（默认关闭以保持现有展示）。 / Hides album artwork on the expanded card for a cleaner lyrics-focused presentation (off by default).</summary>
    public bool HideArtwork { get; init; }
    /// <summary>卡片自定义纯色主题的默认颜色（#RRGGBB）。 / Default custom solid background hex color (#RRGGBB) for cards.</summary>
    public const string DefaultSolidBackgroundColorHex = "#171B24";

    /// <summary>当视觉主题为 <see cref="PlayerVisualTheme.SolidColor"/> 时，展开卡片与桌面卡片使用的自定义纯色底色（#RRGGBB）。 / Custom solid background hex color (#RRGGBB) used by expanded and desktop cards when <see cref="PlayerVisualTheme.SolidColor"/> is selected.</summary>
    public string SolidBackgroundColor { get; init; } = DefaultSolidBackgroundColorHex;

    /// <summary>卡片当前句的首选颜色，空值跟随卡片配色。 / Preferred current line color on both cards, or null for automatic ink.</summary>
    public string? CardLyricColor { get; init; }

    /// <summary>纯色主题是否默认根据当前专辑封面自动提取单色（开启时切歌平滑换色，关闭或手动调色后使用 <see cref="SolidBackgroundColor"/>）。 / Whether <see cref="PlayerVisualTheme.SolidColor"/> automatically samples a clean solid pigment from the active album cover by default (falls back to <see cref="SolidBackgroundColor"/> when disabled or without artwork).</summary>
    public bool SolidFollowArtwork { get; init; } = true;

    /// <summary>专注模式是否显示双语译文副行（默认关闭以保持纯净影院排版）。 / Whether Focus Mode displays bilingual translation sub-lines (off by default to preserve cinema minimalism).</summary>
    public bool FocusBilingualEnabled { get; init; }

    /// <summary>是否在展开卡片中启用 3D 光学柱面歌词滚轮特效（关闭时退回平面顺滑滚动）。 / Enables the 3D optical cylinder lyric drum effect on the expanded card (falls back to flat vertical glide when off).</summary>
    public bool LyricDrumEnabled { get; init; } = true;

    /// <summary>任务栏展开卡片允许的最小自由缩放倍率。 / Minimum continuous drag-to-resize scale factor for the expanded taskbar panel.</summary>
    public const double MinimumPanelScale = 0.80;

    /// <summary>任务栏展开卡片允许的最大自由缩放倍率。 / Maximum continuous drag-to-resize scale factor for the expanded taskbar panel.</summary>
    public const double MaximumPanelScale = 1.35;

    /// <summary>任务栏展开卡片的默认原生缩放倍率（100%）。 / Default native scale factor (100%) for the expanded taskbar panel.</summary>
    public const double DefaultPanelScale = 1.0;

    /// <summary>任务栏展开卡片的自由拖拽缩放倍率（0.80–1.35，默认 1.00）。 / Continuous drag-to-resize scale factor for the expanded taskbar panel, clamped to [0.80, 1.35] (default 1.00).</summary>
    public double PanelScale { get; init; } = DefaultPanelScale;

    public static FullPanelPresentationSettings Default { get; } = new();

    internal static int NormalizeIntensity(int percent) =>
        (int)(Math.Round(Math.Clamp(percent, 0, 100) / 10d) * 10);

    public FullPanelPresentationSettings Normalize() => this with
    {
        CausticsMaterial = CausticsMaterial.Normalize(GradFlowMaterialSettings.Caustics),
        AuroraMaterial = AuroraMaterial.Normalize(),
        VisualTheme = Enum.IsDefined(VisualTheme) ? VisualTheme : PlayerVisualTheme.Default,
        CardLyricColor = Classes.Utils.ColorHex.TryParse(CardLyricColor, out var lyricColor)
            ? Classes.Utils.ColorHex.Format(lyricColor) : null,
        SolidBackgroundColor = Classes.Utils.ColorHex.TryParse(SolidBackgroundColor, out var solidColor)
            ? Classes.Utils.ColorHex.Format(solidColor)
            : DefaultSolidBackgroundColorHex,
        MelodyStyle = Enum.IsDefined(MelodyStyle) ? MelodyStyle : PanelMelodyStyle.Auto,
        InterludeStyle = Enum.IsDefined(InterludeStyle) ? InterludeStyle : PanelMelodyStyle.Dots,
        CoverRevolutionSeconds = double.IsFinite(CoverRevolutionSeconds)
            ? Math.Clamp(Math.Round(CoverRevolutionSeconds), 12, 60) : Default.CoverRevolutionSeconds,
        MotionIntensityPercent = NormalizeIntensity(MotionIntensityPercent),
        PanelScale = !double.IsFinite(PanelScale) || PanelScale <= 0
            ? DefaultPanelScale
            : Math.Round(Math.Clamp(PanelScale, MinimumPanelScale, MaximumPanelScale), 3)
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
