using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 任务栏胶囊发光策略（Capsule Glow Policy）：
/// 负责计算胶囊底色、高光微光描边与环境微光层（Ambient Glow）在不同播放、交互与主题状态下的视觉参数。
/// </summary>
public static class CapsuleGlowPolicy
{
    /// <summary>深色主题下播放静置的微光层不透明度。/ Playing rest-state glow opacity in dark theme.</summary>
    public const double DarkPlayingRestOpacity = 0.95;

    /// <summary>深色主题下播放悬停的微光层不透明度。/ Playing hover-state glow opacity in dark theme.</summary>
    public const double DarkPlayingHoverOpacity = 1.00;

    /// <summary>深色主题下暂停静置的微光层不透明度。/ Paused rest-state glow opacity in dark theme.</summary>
    public const double DarkPausedRestOpacity = 0.20;

    /// <summary>深色主题下暂停悬停的微光层不透明度。/ Paused hover-state glow opacity in dark theme.</summary>
    public const double DarkPausedHoverOpacity = 0.55;

    /// <summary>浅色主题下微光层透明度折减比例。/ Light theme glow opacity scale factor.</summary>
    public const double LightThemeScale = 0.65;

    /// <summary>Exterior light supports the record and content; pause becomes a quiet residual light.</summary>
    public static double ResolveRimOpacity(bool isConnected, bool isPlaying, bool isHovered, bool isDarkTheme)
    {
        if (!isConnected) return 0;
        double opacity = isPlaying ? (isHovered ? 1.00 : 0.90) : (isHovered ? 0.62 : 0.34);
        return isDarkTheme ? opacity : opacity * 0.72;
    }

    /// <summary>The neutral outline stays legible when the localized reflection fades or the record is hidden.</summary>
    public static double ResolveStrokeOpacity(bool isDarkTheme, bool isPlaying, bool isHovered) =>
        isDarkTheme ? (isHovered ? 0.56 : isPlaying ? 0.42 : 0.32) : (isHovered ? 0.60 : 0.50);

    /// <summary>
    /// 计算环境微光层的目标不透明度。
    /// </summary>
    public static double ResolveGlowOpacity(bool isConnected, bool isPlaying, bool isHovered, bool isDarkTheme)
    {
        if (!isConnected)
            return 0.0;

        double opacity;
        if (isPlaying)
        {
            opacity = isHovered ? DarkPlayingHoverOpacity : DarkPlayingRestOpacity;
        }
        else
        {
            opacity = isHovered ? DarkPausedHoverOpacity : DarkPausedRestOpacity;
        }

        if (!isDarkTheme)
        {
            opacity *= LightThemeScale;
        }

        return opacity;
    }

    /// <summary>
    /// 对原始强调色进行光学发光度自适应校准：
    /// 1. 过暗的纯灰/近黑（饱和度极低）：提纯为纯净中性月光银（#C4C6CA），绝不注入偏青或冷蓝；
    /// 2. 过暗的彩色（Luma &lt; 90）：在 OKLCH 空间内保色相升亮，保持宝石通透感；
    /// 3. 明亮色保持原样。
    /// </summary>
    public static Color ResolveLuminousAccent(Color rawAccent)
    {
        double luma = 0.299 * rawAccent.R + 0.587 * rawAccent.G + 0.114 * rawAccent.B;
        if (luma < 90)
        {
            int spread = Math.Max(rawAccent.R, Math.Max(rawAccent.G, rawAccent.B)) -
                         Math.Min(rawAccent.R, Math.Min(rawAccent.G, rawAccent.B));
            var ok = OklchColor.FromColor(rawAccent);
            if (spread < 12 || OpticalColorCurve.IsNeutralChroma(ok.C))
                return Color.FromRgb(0xC4, 0xC6, 0xCA);

            double maxC = OklchColor.MaxSrgbChroma(ok.L, ok.H);
            double cRel = maxC > 1e-4 ? Math.Clamp(ok.C / maxC, 0.0, 1.0) : 0.0;
            double h = OpticalColorCurve.RefineOpticalHue(ok.H, ok.L, cRel);
            double c = OpticalColorCurve.MapOpticalChroma(ok.C, cRel, h, isDarkTheme: true);
            return new OklchColor(0.66, c, h).ToColor();
        }

        return rawAccent;
    }

    /// <summary>
    /// 计算唱片同心日冕光环（Artwork Aurora Glow）的四段径向停止点颜色。
    /// </summary>
    public static (Color Core, Color Bloom, Color Edge, Color Fade) ResolveAuroraGradientStops(Color accent, bool isDarkTheme)
    {
        var luminous = ResolveLuminousAccent(accent);
        if (isDarkTheme)
        {
            return (
                Color.FromArgb(0x55, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x28, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x0A, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x00, luminous.R, luminous.G, luminous.B)
            );
        }
        else
        {
            return (
                Color.FromArgb(0x38, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x1C, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x06, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x00, luminous.R, luminous.G, luminous.B)
            );
        }
    }

    /// <summary>
    /// 计算全域环境微光（AmbientGlow）的四段停止点颜色。
    /// </summary>
    public static (Color Start, Color Bloom, Color Mid, Color End) ResolveGradientStops(Color accent, bool isDarkTheme)
    {
        var luminous = ResolveLuminousAccent(accent);
        if (isDarkTheme)
        {
            return (
                Color.FromArgb(0x14, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x06, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x00, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x00, luminous.R, luminous.G, luminous.B)
            );
        }
        else
        {
            return (
                Color.FromArgb(0x10, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x04, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x00, luminous.R, luminous.G, luminous.B),
                Color.FromArgb(0x00, luminous.R, luminous.G, luminous.B)
            );
        }
    }

    /// <summary>
    /// 解析液态进度条与流动液头的强调色。
    /// </summary>
    public static Color ResolveProgressBarColor(Color accent, bool isDarkTheme = true)
    {
        return ResolveLuminousAccent(accent);
    }

    /// <summary>
    /// Sample the dominant artwork hue through the unified OKLCH sampler.
    /// </summary>
    public static (Color Primary, Color Secondary, bool IsChromatic)? ExtractArtworkProgressColors(ImageSource? artwork)
    {
        if (!ArtworkColorSampler.TrySample(artwork, out var sample))
            return null;

        return (sample.RawPrimary, sample.RawSecondary, sample.IsChromatic);
    }

    /// <summary>
    /// 解析任务栏静置底轨的三段微光渐变与轨道底色（单色兼容重载）。
    /// </summary>
    public static (Color Tail, Color Body, Color Tip, Color Track) ResolveProgressRailPalette(Color accent, bool isDarkTheme)
    {
        var full = ResolveProgressRailPalette(accent, secondary: null, isDarkTheme: isDarkTheme);
        return (full.Tail, full.Body, full.Tip, full.TrackStart);
    }

    /// <summary>
    /// Resolves a cohesive OKLCH progress rail palette matching the capsule rim light while meeting surface contrast.
    /// </summary>
    public static (Color Tail, Color Body, Color Tip, Color TrackStart, Color TrackEnd, Color TipSheen, Color RimStart, Color RimEnd, Color GlowStart, Color GlowEnd) ResolveProgressRailPalette(
        Color primary, Color? secondary, bool isDarkTheme, bool isChromatic = true, bool useFocusPalette = false)
    {
        var ok = OklchColor.FromColor(primary);
        bool chromatic = isChromatic && !OpticalColorCurve.IsNeutralChroma(ok.C);
        var surface = isDarkTheme ? Color.FromRgb(23, 25, 33) : Color.FromRgb(237, 241, 246);

        Color tailInk, bodyInk, tipInk;
        if (!chromatic)
        {
            if (isDarkTheme)
            {
                tailInk = Color.FromRgb(0xA4, 0xA6, 0xA8);
                bodyInk = Color.FromRgb(0xC4, 0xC6, 0xC8);
                tipInk = Color.FromRgb(0xF0, 0xF1, 0xF3);
            }
            else
            {
                tailInk = Color.FromRgb(0x58, 0x5A, 0x5C);
                bodyInk = Color.FromRgb(0x40, 0x42, 0x44);
                tipInk = Color.FromRgb(0x24, 0x26, 0x28);
            }
        }
        else
        {
            double maxC = OklchColor.MaxSrgbChroma(ok.L, ok.H);
            double cRel = maxC > 1e-4 ? Math.Clamp(ok.C / maxC, 0.0, 1.0) : 0.0;
            double h = OpticalColorCurve.RefineOpticalHue(ok.H, ok.L, cRel);
            double cBase = OpticalColorCurve.MapOpticalChroma(ok.C, cRel, h, isDarkTheme);

            double tipHue = h;
            if (secondary is { } neighbor && neighbor != primary)
            {
                var nOk = OklchColor.FromColor(neighbor);
                if (nOk.C >= 0.025 && OklchColor.HueDistance(ok.H, nOk.H) <= 52.0)
                {
                    double nMaxC = OklchColor.MaxSrgbChroma(nOk.L, nOk.H);
                    double nRel = nMaxC > 1e-4 ? Math.Clamp(nOk.C / nMaxC, 0.0, 1.0) : 0.0;
                    double nRefined = OpticalColorCurve.RefineOpticalHue(nOk.H, nOk.L, nRel);
                    tipHue = OklchColor.LerpHue(h, nRefined, 0.18);
                }
            }

            if (isDarkTheme)
            {
                double tailL = Math.Clamp(OpticalColorCurve.OpticalRimLightness(h, true) - 0.04, 0.67, 0.77);
                double bodyL = Math.Clamp(tailL + 0.06, 0.73, 0.83);
                bodyL = LiftLightnessForContrast(bodyL, cBase, h, surface, 5.3);
                double bodyChroma = bodyL > 0.85 ? cBase * Math.Max(0.45, 1.0 - (bodyL - 0.85) * 4.0) : cBase;
                bodyInk = new OklchColor(bodyL, bodyChroma, h).ToColor();
                tailInk = new OklchColor(Math.Max(0.64, bodyL - 0.06), cBase * 0.96, h).ToColor();
                tipInk = new OklchColor(Math.Min(0.93, bodyL + 0.11), cBase * 0.52, tipHue).ToColor();
            }
            else
            {
                double bodyL = Math.Clamp(OpticalColorCurve.OpticalRimLightness(h, false) - 0.04, 0.40, 0.50);
                bodyL = DeepenLightnessForContrast(bodyL, cBase, h, surface, 5.4);
                bodyInk = new OklchColor(bodyL, cBase, h).ToColor();
                tailInk = new OklchColor(Math.Min(0.56, bodyL + 0.055), cBase * 0.90, h).ToColor();
                tipInk = new OklchColor(Math.Max(0.24, bodyL - 0.065), cBase * 0.95, tipHue).ToColor();
            }
        }

        var track = isDarkTheme ? Colors.White : Color.FromRgb(24, 29, 37);
        if (useFocusPalette)
        {
            tailInk = PanelColorFieldPolicy.SoftenColor(tailInk, 0.62, 0.060, maxLightness: isDarkTheme ? 0.69 : 1);
            bodyInk = PanelColorFieldPolicy.SoftenColor(bodyInk, 0.62, 0.061, maxLightness: isDarkTheme ? 0.75 : 1);
            tipInk = PanelColorFieldPolicy.SoftenColor(tipInk, 0.62, 0.052, maxLightness: isDarkTheme ? 0.81 : 1);
        }
        static Color WithOpacity(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
        return (WithOpacity(tailInk, 0xD6), WithOpacity(bodyInk, 0xE3), WithOpacity(tipInk, 0xF2),
            WithOpacity(track, 0x25), WithOpacity(track, 0x1C), WithOpacity(tipInk, useFocusPalette ? (byte)0x20 : (byte)0x32),
            WithOpacity(tailInk, 0xA6), WithOpacity(tipInk, useFocusPalette ? (byte)0xA0 : (byte)0xC8),
            WithOpacity(tailInk, useFocusPalette ? (byte)0x18 : (byte)0x2C), WithOpacity(tipInk, useFocusPalette ? (byte)0x28 : (byte)0x46));
    }

    /// <summary>
    /// Resolves a cohesive 3-stop spectrum palette from the capsule accent, staying pure silver for monochrome artwork.
    /// </summary>
    public static (Color Core, Color Mid, Color Edge) ResolveSpectrumPalette(Color accent, bool isChromatic, bool isDarkTheme)
    {
        var ok = OklchColor.FromColor(accent);
        if (!isChromatic || OpticalColorCurve.IsNeutralChroma(ok.C))
        {
            return isDarkTheme
                ? (Color.FromRgb(0xEA, 0xEB, 0xED), Color.FromRgb(0xCB, 0xCC, 0xCE), Color.FromRgb(0xA2, 0xA4, 0xA6))
                : (Color.FromRgb(0x3C, 0x3D, 0x3F), Color.FromRgb(0x54, 0x55, 0x57), Color.FromRgb(0x70, 0x72, 0x74));
        }

        double maxC = OklchColor.MaxSrgbChroma(ok.L, ok.H);
        double cRel = maxC > 1e-4 ? Math.Clamp(ok.C / maxC, 0.0, 1.0) : 0.0;
        double h = OpticalColorCurve.RefineOpticalHue(ok.H, ok.L, cRel);
        double c = OpticalColorCurve.MapOpticalChroma(ok.C, cRel, h, isDarkTheme);

        if (isDarkTheme)
        {
            return (
                new OklchColor(0.87, c * 0.42, h).ToColor(),
                new OklchColor(0.78, c * 0.76, h).ToColor(),
                new OklchColor(0.68, c * 0.95, h).ToColor());
        }

        return (
            new OklchColor(0.38, c * 0.72, h).ToColor(),
            new OklchColor(0.46, c * 0.85, h).ToColor(),
            new OklchColor(0.54, c * 0.92, h).ToColor());
    }

    /// <summary>
    /// 解析多频声光剧场的谐波色板：保留原专辑主色家族，并衍生协调的第二流光色、高亮珠光芯与可读性底衬色；
    /// 黑白/低饱和封面自动退回月光银与冷石墨，不强行染彩。
    /// Resolves the harmonic palette for the Acoustic Kinetic Stage: keeps monochrome covers neutral silver/graphite
    /// and derives harmonious primary, complementary secondary, pearl core, and scrim colors for chromatic artwork.
    /// </summary>
    public static (Color Primary, Color Secondary, Color Core, Color Scrim) ResolveKineticStagePalette(
        Color primary, Color? secondary, bool isChromatic, bool isDarkTheme)
    {
        var scrim = isDarkTheme ? Color.FromRgb(0x0B, 0x0E, 0x16) : Color.FromRgb(0xF4, 0xF6, 0xFA);
        var ok = OklchColor.FromColor(primary);
        if (!isChromatic || OpticalColorCurve.IsNeutralChroma(ok.C))
        {
            return isDarkTheme
                ? (Color.FromRgb(0xC8, 0xCE, 0xD8), Color.FromRgb(0xE6, 0xEC, 0xF5), Color.FromRgb(0xF8, 0xFA, 0xFD), scrim)
                : (Color.FromRgb(0x46, 0x4E, 0x5A), Color.FromRgb(0x64, 0x6E, 0x7E), Color.FromRgb(0x26, 0x2B, 0x34), scrim);
        }

        double maxC = OklchColor.MaxSrgbChroma(ok.L, ok.H);
        double cRel = maxC > 1e-4 ? Math.Clamp(ok.C / maxC, 0.0, 1.0) : 0.0;
        double h1 = OpticalColorCurve.RefineOpticalHue(ok.H, ok.L, cRel);
        double c1 = OpticalColorCurve.MapOpticalChroma(ok.C, cRel, h1, isDarkTheme);

        double h2 = (h1 + 44.0) % 360.0;
        double c2 = c1 * 0.92;
        if (secondary is { } neighbor && neighbor != primary)
        {
            var nOk = OklchColor.FromColor(neighbor);
            if (!OpticalColorCurve.IsNeutralChroma(nOk.C) && OklchColor.HueDistance(ok.H, nOk.H) >= 18.0)
            {
                double nMaxC = OklchColor.MaxSrgbChroma(nOk.L, nOk.H);
                double nRel = nMaxC > 1e-4 ? Math.Clamp(nOk.C / nMaxC, 0.0, 1.0) : 0.0;
                h2 = OpticalColorCurve.RefineOpticalHue(nOk.H, nOk.L, nRel);
                c2 = OpticalColorCurve.MapOpticalChroma(nOk.C, nRel, h2, isDarkTheme);
            }
        }

        if (isDarkTheme)
        {
            var pColor = new OklchColor(0.72, Math.Max(0.08, c1), h1).ToColor();
            var sColor = new OklchColor(0.80, Math.Max(0.08, c2), h2).ToColor();
            var core = new OklchColor(0.93, c1 * 0.35, h1).ToColor();
            return (pColor, sColor, core, scrim);
        }

        var lightPrimary = new OklchColor(0.48, Math.Max(0.08, c1), h1).ToColor();
        var lightSecondary = new OklchColor(0.44, Math.Max(0.08, c2), h2).ToColor();
        var lightCore = new OklchColor(0.30, c1 * 0.75, h1).ToColor();
        return (lightPrimary, lightSecondary, lightCore, scrim);
    }

    private static double LiftLightnessForContrast(double startL, double chroma, double hue, Color surface, double minimumRatio)
    {
        if (PanelArtworkPalettePolicy.ContrastRatio(new OklchColor(startL, chroma, hue).ToColor(), surface) >= minimumRatio)
            return startL;

        double low = startL, high = 0.94;
        for (int i = 0; i < 10; i++)
        {
            double mid = (low + high) * 0.5;
            double c = mid > 0.85 ? chroma * Math.Max(0.45, 1.0 - (mid - 0.85) * 4.0) : chroma;
            if (PanelArtworkPalettePolicy.ContrastRatio(new OklchColor(mid, c, hue).ToColor(), surface) >= minimumRatio)
                high = mid;
            else
                low = mid;
        }
        return high;
    }

    private static double DeepenLightnessForContrast(double startL, double chroma, double hue, Color surface, double minimumRatio)
    {
        if (PanelArtworkPalettePolicy.ContrastRatio(new OklchColor(startL, chroma, hue).ToColor(), surface) >= minimumRatio)
            return startL;

        double low = 0.20, high = startL;
        for (int i = 0; i < 10; i++)
        {
            double mid = (low + high) * 0.5;
            if (PanelArtworkPalettePolicy.ContrastRatio(new OklchColor(mid, chroma, hue).ToColor(), surface) >= minimumRatio)
                low = mid;
            else
                high = mid;
        }
        return low;
    }

    /// <summary>
    /// 解析底轨不透明度：播放时饱满清晰，暂停时轻收静默，悬停时温和唤醒。
    /// Resolves bottom-rail opacity: full clarity while playing, calm restraint while paused, gently waking on hover.
    /// </summary>
    public static double ResolveProgressRailOpacity(bool isPlaying, bool isHovered) =>
        isPlaying ? 1.0 : (isHovered ? 0.89 : 0.78);

    /// <summary>
    /// 解析进度条外框光晕强度：与胶囊外框光效同频呼吸——播放时柔和环绕，悬停微亮，暂停退为极淡余韵。
    /// Resolves progress-rail outer rim glow intensity matching the capsule rim light cadence.
    /// </summary>
    public static double ResolveProgressRailGlowOpacity(bool isPlaying, bool isHovered, bool isDarkTheme)
    {
        double baseOpacity = isPlaying ? (isHovered ? 0.44 : 0.32) : (isHovered ? 0.22 : 0.12);
        return isDarkTheme ? baseOpacity : baseOpacity * 0.68;
    }

    /// <summary>
    /// The permanent one-DIP edge separates the shell from the taskbar behind it.
    /// Artwork hue is drawn by CapsuleRimLight at the record's actual position.
    /// </summary>
    public static (Color Start, Color Mid, Color End) ResolveBorderGradientStops(
        bool isConnected, bool isPlaying, bool isHovered, bool isDarkTheme)
    {
        if (!isConnected)
            return (Colors.Transparent, Colors.Transparent, Colors.Transparent);

        Color neutral = isDarkTheme ? Color.FromRgb(244, 244, 244) : Color.FromRgb(43, 43, 43);
        byte top = (byte)(isHovered ? 0x4E : isPlaying ? 0x3A : 0x2A);
        byte mid = (byte)(isHovered ? 0x22 : isPlaying ? 0x17 : 0x11);
        byte bottom = (byte)(isHovered ? 0x0E : isPlaying ? 0x08 : 0x05);
        return (WithAlpha(top), WithAlpha(mid), WithAlpha(bottom));

        Color WithAlpha(byte alpha) => Color.FromArgb(alpha, neutral.R, neutral.G, neutral.B);
    }

    // Bound the lightness of the album tint so a pale sleeve and a nearly black one
    // both leave room for the foreground and for the moving reflection above the glass.
    internal static (Color Album, Color Reading) ResolveDarkGlassTones(Color accent, bool chromatic)
    {
        var source = OklchColor.FromColor(accent);
        double chroma = chromatic ? source.C : 0;
        return (new OklchColor(0.49, Math.Min(0.095, chroma * 0.75), source.H).ToColor(),
                new OklchColor(0.34, Math.Min(0.035, chroma * 0.30), source.H).ToColor());
    }

    public static Color ResolveBorderColor(bool isConnected, bool isPlaying, bool isHovered, bool isDarkTheme)
    {
        return ResolveBorderGradientStops(isConnected, isPlaying, isHovered, isDarkTheme).Start;
    }

    /// <summary>
    /// 计算胶囊底色：深色采用深邃通透的黑曜石毛玻璃（#10131B / #141722），
    /// 确保胶囊保持纯净深邃的玻璃质感，避免整根胶囊被背景色染浑。
    /// </summary>
    public static Color ResolveBackgroundColor(bool isConnected, bool isPlaying, bool isHovered, bool isDarkTheme)
    {
        if (!isConnected)
            return Colors.Transparent;

        if (isDarkTheme)
        {
            if (isPlaying)
            {
                return isHovered
                    ? Color.FromArgb(0x45, 0x14, 0x17, 0x22)
                    : Color.FromArgb(0x35, 0x10, 0x13, 0x1B);
            }
            else
            {
                return isHovered
                    ? Color.FromArgb(0x38, 0x14, 0x17, 0x22)
                    : Color.FromArgb(0x28, 0x10, 0x13, 0x1B);
            }
        }
        else
        {
            if (isPlaying)
            {
                return isHovered
                    ? Color.FromArgb(0x50, 0xEA, 0xEE, 0xF5)
                    : Color.FromArgb(0x38, 0xF4, 0xF6, 0xFA);
            }
            else
            {
                return isHovered
                    ? Color.FromArgb(0x44, 0xEA, 0xEE, 0xF5)
                    : Color.FromArgb(0x2E, 0xF4, 0xF6, 0xFA);
            }
        }
    }

    /// <summary>
    /// 计算内部填充层（如 AmbientGlow）的圆角半径：
    /// 外层 MainBorder 拥有 1px 边框厚度时，内部子元素在数学几何上对应的内圆角半径为 R - 1，
    /// 确保内部光晕在四个拐角弧线与外边框严格同心吻合，消除边缘毛刺、脱节或重影瑕疵。
    /// </summary>
    public static CornerRadius ResolveInnerCornerRadius(CornerRadius outerRadius, double borderThickness = 1.0)
    {
        return new CornerRadius(
            Math.Max(0, outerRadius.TopLeft - borderThickness),
            Math.Max(0, outerRadius.TopRight - borderThickness),
            Math.Max(0, outerRadius.BottomRight - borderThickness),
            Math.Max(0, outerRadius.BottomLeft - borderThickness));
    }
}
