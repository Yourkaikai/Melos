using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 极致晶莹无色光学纯净水的双极色板：水体中腹极度通透无雾，依靠高反差 3D 液面丝绸反射、
/// Snell 全内反射暗亮交界、凸透镜底壁焦散光核、厚玻璃端帽折光与玻璃蚀刻 UI 渐变塑造摄影级水晶液态质感。
/// High-craft colorless optical pure-water palette: ultra-clear haze-free fluid core driven by high-contrast 3D
/// surface specular silk, Snell undersurface reflection, convex-lens bottom caustic nodes, thick-glass end-cap
/// highlights, and glass-etched UI ink gradients.
/// </summary>
public readonly record struct CapsuleWaterPalette(
    bool IsDarkSurface,
    double DispersionHue,
    double DispersionChroma,
    Color ChamberTop,
    Color ChamberBottom,
    Color ChamberInnerRim,
    Color WaterTopTransmittance,
    Color WaterMidTransmittance,
    Color WaterBottomTransmittance,
    Color BackSurfaceFill,
    Color BackSurfaceRim,
    Color WetGlassVeil,
    Color CausticLight,
    Color CausticFloorBounce,
    Color MeniscusHighlight,
    Color MeniscusGlow,
    Color MeniscusInternalShadow,
    Color GlassTopSheen,
    Color RimWaterGlow,
    Color OuterWaterHalo,
    Color ChamberInk,
    Color ChamberInkLower,
    Color ChamberMuted,
    Color WaterInk,
    Color WaterMuted);

/// <summary>
/// 在 OKLCH 感知空间内解析极致晶莹无色光学纯净水色板：延续双极黑曜石水晶 / 白玉水晶材质基因，
/// 将水体色度严格约束在白水晶光学色散区间（C &lt;= 0.020），确保深浅任务栏均呈现高反差、无灰雾、无染漆的清透水感。
/// Resolves the perceptual OKLCH palette for ultra-clear colorless pure water across dark and light taskbars,
/// bounding chroma to crystal dispersion levels for jewel-like clarity without paint tint or milky haze.
/// </summary>
public static class CapsuleWaterPalettePolicy
{
    /// <summary>纯净无色水的默认极微冷石英光学色相（仅用于低色度白水晶棱镜色散）。 / Neutral quartz optical hue used only at ultra-low dispersion chroma.</summary>
    public const double NeutralQuartzHue = 220.0;

    /// <summary>水体主体的最大允许 OKLCH 色度（确保肉眼始终为无色透明晶莹纯水）。 / Maximum OKLCH chroma for the liquid body so it always reads as pure colorless water.</summary>
    public const double MaxColorlessBodyChroma = 0.020;

    /// <summary>
    /// 根据当前专辑环境色、表面深浅极性、专注配色与系统高对比度解析晶莹无色水色板。
    /// Resolves the crystal-clear colorless water palette from album ambient hue, surface polarity, focus mode, and high-contrast state.
    /// </summary>
    public static CapsuleWaterPalette Resolve(
        Color? albumAccent,
        bool isDarkSurface,
        bool useFocusPalette = false,
        bool highContrast = false)
    {
        if (highContrast)
            return ResolveHighContrast(isDarkSurface);

        double dispersionHue = NeutralQuartzHue;
        double albumStrength = 0.0;
        if (albumAccent is { A: >= 128 } accent)
        {
            var ok = OklchColor.FromColor(accent);
            double gamut = OklchColor.MaxSrgbChroma(ok.L, ok.H);
            double sat = gamut > 0.001 ? Math.Clamp(ok.C / gamut, 0.0, 1.0) : 0.0;
            double gate = Math.Clamp((ok.C - 0.012) / 0.028, 0.0, 1.0);
            albumStrength = sat * gate * (useFocusPalette ? 0.45 : 1.0);
            if (albumStrength > 0.001)
                dispersionHue = OklchColor.LerpHue(NeutralQuartzHue, ok.H, 0.36 * albumStrength);
        }

        double focusScale = useFocusPalette ? 0.62 : 1.0;
        double bodyChroma = Math.Clamp((0.005 + 0.010 * albumStrength) * focusScale, 0.002, MaxColorlessBodyChroma);

        return isDarkSurface
            ? BuildDarkCrystalWater(dispersionHue, bodyChroma, useFocusPalette)
            : BuildLightCrystalWater(dispersionHue, bodyChroma, useFocusPalette);
    }

    private static CapsuleWaterPalette BuildDarkCrystalWater(double hue, double c, bool focus)
    {
        // A graphite cavity leaves room below the bright crest for a visible transmission gradient.
        var chamberTop = WithAlpha(new OklchColor(0.215, c * 0.65, hue).ToColor(), 226);
        var chamberBottom = WithAlpha(new OklchColor(0.169, c * 0.52, hue).ToColor(), 238);
        var chamberInnerRim = WithAlpha(new OklchColor(0.88, c * 0.32, hue).ToColor(), 76);

        var waterTop = WithAlpha(new OklchColor(0.89, c * 0.92, hue).ToColor(), focus ? (byte)54 : (byte)68);
        var waterMid = WithAlpha(new OklchColor(0.81, c, hue).ToColor(), focus ? (byte)34 : (byte)45);
        var waterBottom = WithAlpha(new OklchColor(0.82, c * 0.88, hue).ToColor(), focus ? (byte)52 : (byte)66);

        var backFill = WithAlpha(new OklchColor(0.88, c * 0.50, hue).ToColor(), focus ? (byte)20 : (byte)30);
        var backRim = WithAlpha(new OklchColor(0.97, c * 0.20, hue).ToColor(), focus ? (byte)70 : (byte)104);
        var wetVeil = WithAlpha(new OklchColor(0.96, c * 0.24, hue).ToColor(), 26);

        var causticLight = WithAlpha(new OklchColor(0.984, c * 0.42, hue).ToColor(), focus ? (byte)124 : (byte)180);
        var causticFloor = WithAlpha(new OklchColor(0.92, 0.018 + c * 0.65, hue).ToColor(), focus ? (byte)144 : (byte)203);

        var meniscusHighlight = Color.FromArgb(focus ? (byte)224 : (byte)255, 0xFF, 0xFF, 0xFF);
        var meniscusGlow = WithAlpha(new OklchColor(0.97, c * 0.32, hue).ToColor(), focus ? (byte)58 : (byte)96);
        var meniscusShadow = WithAlpha(new OklchColor(0.02, c * 0.14, hue).ToColor(), 196);

        var glassTopSheen = Color.FromArgb(136, 0xFF, 0xFF, 0xFF);
        var rimWaterGlow = WithAlpha(new OklchColor(0.98, c * 0.28, hue).ToColor(), focus ? (byte)146 : (byte)206);
        var outerWaterHalo = WithAlpha(new OklchColor(0.94, c * 0.48, hue).ToColor(), focus ? (byte)38 : (byte)64);

        var chamberBgOpaque = new OklchColor(0.19, c * 0.58, hue).ToColor();
        var chamberInk = EnsureContrast(new OklchColor(0.98, c * 0.10, hue).ToColor(), chamberBgOpaque, 11.0, lighten: true);
        var chamberInkLower = EnsureContrast(new OklchColor(0.84, c * 0.22, hue).ToColor(), chamberBgOpaque, 8.2, lighten: true);
        var chamberMuted = WithAlpha(chamberInkLower, 184);

        var waterEffectiveBg = CompositeOver(waterMid, chamberBgOpaque);
        var waterInk = EnsureContrast(Colors.White, waterEffectiveBg, 8.5, lighten: true);
        var waterMuted = WithAlpha(waterInk, 212);

        return new CapsuleWaterPalette(
            IsDarkSurface: true,
            DispersionHue: hue,
            DispersionChroma: c,
            ChamberTop: chamberTop,
            ChamberBottom: chamberBottom,
            ChamberInnerRim: chamberInnerRim,
            WaterTopTransmittance: waterTop,
            WaterMidTransmittance: waterMid,
            WaterBottomTransmittance: waterBottom,
            BackSurfaceFill: backFill,
            BackSurfaceRim: backRim,
            WetGlassVeil: wetVeil,
            CausticLight: causticLight,
            CausticFloorBounce: causticFloor,
            MeniscusHighlight: meniscusHighlight,
            MeniscusGlow: meniscusGlow,
            MeniscusInternalShadow: meniscusShadow,
            GlassTopSheen: glassTopSheen,
            RimWaterGlow: rimWaterGlow,
            OuterWaterHalo: outerWaterHalo,
            ChamberInk: chamberInk,
            ChamberInkLower: chamberInkLower,
            ChamberMuted: chamberMuted,
            WaterInk: waterInk,
            WaterMuted: waterMuted);
    }

    private static CapsuleWaterPalette BuildLightCrystalWater(double hue, double c, bool focus)
    {
        // High-clarity frosted-edge crystal vessel on bright taskbar: spotless clear opal glass.
        var chamberTop = WithAlpha(new OklchColor(0.992, c * 0.22, hue).ToColor(), 228);
        var chamberBottom = WithAlpha(new OklchColor(0.956, c * 0.28, hue).ToColor(), 238);
        var chamberInnerRim = WithAlpha(new OklchColor(0.38, c * 0.44, hue).ToColor(), 82);

        // Transmitted light loses some brightness with depth, leaving headroom for white surface reflections.
        var waterTop = WithAlpha(new OklchColor(0.68, c * 0.92, hue).ToColor(), focus ? (byte)57 : (byte)77);
        var waterMid = WithAlpha(new OklchColor(0.70, c, hue).ToColor(), focus ? (byte)63 : (byte)84);
        var waterBottom = WithAlpha(new OklchColor(0.53, c * 0.96, hue).ToColor(), focus ? (byte)76 : (byte)101);

        var backFill = WithAlpha(new OklchColor(0.72, c * 0.72, hue).ToColor(), focus ? (byte)36 : (byte)50);
        var backRim = WithAlpha(new OklchColor(0.38, c * 0.64, hue).ToColor(), focus ? (byte)78 : (byte)112);
        var wetVeil = WithAlpha(new OklchColor(0.70, c * 0.52, hue).ToColor(), 42);

        var causticLight = Color.FromArgb(focus ? (byte)174 : (byte)228, 0xFF, 0xFF, 0xFF);
        var causticFloor = Color.FromArgb(focus ? (byte)204 : (byte)248, 0xFF, 0xFF, 0xFF);

        var meniscusHighlight = Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
        var meniscusGlow = Color.FromArgb(focus ? (byte)132 : (byte)184, 0xFF, 0xFF, 0xFF);
        var meniscusShadow = WithAlpha(new OklchColor(0.32, 0.016 + c * 0.78, hue).ToColor(), focus ? (byte)140 : (byte)188);

        var glassTopSheen = Color.FromArgb(204, 0xFF, 0xFF, 0xFF);
        var rimWaterGlow = WithAlpha(new OklchColor(0.36, c * 0.78, hue).ToColor(), focus ? (byte)118 : (byte)168);
        var outerWaterHalo = WithAlpha(new OklchColor(0.50, c * 0.66, hue).ToColor(), focus ? (byte)32 : (byte)54);

        var chamberBgOpaque = new OklchColor(0.972, c * 0.25, hue).ToColor();
        var chamberInk = EnsureContrast(new OklchColor(0.16, c * 0.36, hue).ToColor(), chamberBgOpaque, 11.0, lighten: false);
        var chamberInkLower = EnsureContrast(new OklchColor(0.30, c * 0.48, hue).ToColor(), chamberBgOpaque, 8.2, lighten: false);
        var chamberMuted = WithAlpha(chamberInkLower, 168);

        var waterEffectiveBg = CompositeOver(waterMid, chamberBgOpaque);
        var waterInk = EnsureContrast(new OklchColor(0.10, c * 0.50, hue).ToColor(), waterEffectiveBg, 9.5, lighten: false);
        var waterMuted = WithAlpha(waterInk, 186);

        return new CapsuleWaterPalette(
            IsDarkSurface: false,
            DispersionHue: hue,
            DispersionChroma: c,
            ChamberTop: chamberTop,
            ChamberBottom: chamberBottom,
            ChamberInnerRim: chamberInnerRim,
            WaterTopTransmittance: waterTop,
            WaterMidTransmittance: waterMid,
            WaterBottomTransmittance: waterBottom,
            BackSurfaceFill: backFill,
            BackSurfaceRim: backRim,
            WetGlassVeil: wetVeil,
            CausticLight: causticLight,
            CausticFloorBounce: causticFloor,
            MeniscusHighlight: meniscusHighlight,
            MeniscusGlow: meniscusGlow,
            MeniscusInternalShadow: meniscusShadow,
            GlassTopSheen: glassTopSheen,
            RimWaterGlow: rimWaterGlow,
            OuterWaterHalo: outerWaterHalo,
            ChamberInk: chamberInk,
            ChamberInkLower: chamberInkLower,
            ChamberMuted: chamberMuted,
            WaterInk: waterInk,
            WaterMuted: waterMuted);
    }

    private static CapsuleWaterPalette ResolveHighContrast(bool isDarkSurface)
    {
        var window = SystemColors.WindowColor;
        var text = SystemColors.WindowTextColor;
        var highlight = SystemColors.HighlightColor;
        var onHighlight = SystemColors.HighlightTextColor;
        return new CapsuleWaterPalette(
            IsDarkSurface: isDarkSurface,
            DispersionHue: NeutralQuartzHue,
            DispersionChroma: 0.0,
            ChamberTop: window,
            ChamberBottom: window,
            ChamberInnerRim: text,
            WaterTopTransmittance: highlight,
            WaterMidTransmittance: highlight,
            WaterBottomTransmittance: highlight,
            BackSurfaceFill: WithAlpha(highlight, 130),
            BackSurfaceRim: Colors.Transparent,
            WetGlassVeil: Colors.Transparent,
            CausticLight: Colors.Transparent,
            CausticFloorBounce: Colors.Transparent,
            MeniscusHighlight: onHighlight,
            MeniscusGlow: Colors.Transparent,
            MeniscusInternalShadow: Colors.Transparent,
            GlassTopSheen: Colors.Transparent,
            RimWaterGlow: highlight,
            OuterWaterHalo: Colors.Transparent,
            ChamberInk: text,
            ChamberInkLower: text,
            ChamberMuted: WithAlpha(text, 180),
            WaterInk: onHighlight,
            WaterMuted: WithAlpha(onHighlight, 200));
    }

    private static Color CompositeOver(Color fg, Color bg)
    {
        double a = fg.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round(fg.R * a + bg.R * (1.0 - a)), 0, 255),
            (byte)Math.Clamp(Math.Round(fg.G * a + bg.G * (1.0 - a)), 0, 255),
            (byte)Math.Clamp(Math.Round(fg.B * a + bg.B * (1.0 - a)), 0, 255));
    }

    private static Color EnsureContrast(Color ink, Color background, double minRatio, bool lighten)
    {
        if (PanelArtworkPalettePolicy.ContrastRatio(ink, background) >= minRatio)
            return ink;

        var ok = OklchColor.FromColor(ink);
        double lo = lighten ? ok.L : 0.04;
        double hi = lighten ? 0.995 : ok.L;
        for (int i = 0; i < 12; i++)
        {
            double mid = (lo + hi) * 0.5;
            var candidate = new OklchColor(mid, ok.C * 0.4, ok.H).ToColor();
            bool passes = PanelArtworkPalettePolicy.ContrastRatio(candidate, background) >= minRatio;
            if (lighten)
            {
                if (passes) hi = mid; else lo = mid;
            }
            else
            {
                if (passes) lo = mid; else hi = mid;
            }
        }

        double resolvedL = lighten ? hi : lo;
        return new OklchColor(resolvedL, ok.C * 0.3, ok.H).ToColor();
    }

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
}
