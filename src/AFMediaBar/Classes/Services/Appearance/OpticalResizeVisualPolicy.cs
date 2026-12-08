using System.Windows;
using System.Windows.Media;

namespace AFMediaBar.Classes.Services.Appearance;

/// <summary>
/// 卡片缩放光学折射调色快照：根据专辑实时主色与深浅极性生成高透亮珠光/折射边光色组，
/// 彻底杜绝浅色磨砂玻璃上生硬的纯黑线条。
/// Resolved optical liquid-glass resize light palette derived from the active album color field and polarity,
/// replacing flat opaque dark lines on frosted surfaces with luminous pearlescent & chroma-refracted rim light.
/// </summary>
internal readonly record struct OpticalResizePalette(
    bool IsLightSurface,
    Color LuminousAccent,
    Color SpotlightCore,
    Color SpotlightMid,
    Color SpotlightEdge,
    Color OuterHaloCore,
    Color OuterHaloEdge,
    Color FiligreePeak,
    Color FiligreeWing,
    Color FiligreeUnderEtch,
    Color PerimeterStart,
    Color PerimeterMid,
    Color PerimeterEnd,
    Color DetentFlashCore,
    Color DetentFlashWing,
    Color GaugeFill,
    Color DetentHomeTick);

/// <summary>
/// 展开大卡片与独立桌面卡片共享的极致光学缩放策略：
/// 涵盖专辑自适应玻璃折射光色板、沿边渐变光丝画刷、光标追踪归一化坐标、
/// 轻欠阻尼物理弹簧复位曲线以及 16ms 帧节拍防显存抖动门控。
/// Shared optical liquid-glass resize policy for both the expanded full panel and standalone desktop music card:
/// album-harmonized glass refraction palette, tapered edge/corner filigree brushes, pointer spotlight coordinates,
/// lightly-underdamped spring reset progression, and 16ms frame-cadence resize throttling.
/// </summary>
internal static class OpticalResizeVisualPolicy
{
    /// <summary>拖拽缩放布局提交的最小帧间隔（16ms ≈ 60Hz），防止 1000Hz 鼠标采样导致 D3D9Ex 离屏表面激增。/ Minimum interval between live layered-window resize commits (~60Hz) to prevent D3D9Ex surface churn.</summary>
    internal const double LiveResizeFrameThrottleMs = 16.0;

    /// <summary>物理弹簧复位的标准时长（毫秒）。/ Duration in milliseconds of the lightly-underdamped double-click spring reset.</summary>
    internal const double SpringResetDurationMs = 300.0;

    /// <summary>
    /// 从当前卡片的专辑色场解析光学玻璃缩放调色板（浅色面采用珠光折射+彩晕，深色面采用星光白核+冷暖光晕）。
    /// Resolves the optical resize palette from the active album color field (luminous pearlescent refraction on light glass, starlight bloom on dark glass).
    /// </summary>
    internal static OpticalResizePalette ResolvePalette(PanelColorFieldPolicy.ColorFieldPalette field, bool forceDarkGlass = false)
    {
        bool light = !forceDarkGlass && field.IsLightSurface;
        Color rawAccent = field.AccentHighlight ?? field.ProgressTip;
        if (rawAccent.A == 0 || (rawAccent.R == 0 && rawAccent.G == 0 && rawAccent.B == 0))
            rawAccent = field.Orb1Core;

        Color accent = HarmonizeOpticalAccent(rawAccent, light);
        Color warmWhite = light ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Color.FromRgb(0xF8, 0xFB, 0xFF);

        if (light)
        {
            // Light frosted glass: crisp pearlescent specular edge + delicate inward bevel sheen in the album's own hue.
            return new OpticalResizePalette(
                IsLightSurface: true,
                LuminousAccent: accent,
                SpotlightCore: Color.FromArgb(0xFA, warmWhite.R, warmWhite.G, warmWhite.B),
                SpotlightMid: Color.FromArgb(0xC0, accent.R, accent.G, accent.B),
                SpotlightEdge: Color.FromArgb(0x2A, accent.R, accent.G, accent.B),
                OuterHaloCore: Color.FromArgb(0x64, accent.R, accent.G, accent.B),
                OuterHaloEdge: Color.FromArgb(0x18, accent.R, accent.G, accent.B),
                FiligreePeak: Color.FromArgb(0xFF, warmWhite.R, warmWhite.G, warmWhite.B),
                FiligreeWing: Color.FromArgb(0xCC, accent.R, accent.G, accent.B),
                FiligreeUnderEtch: Color.FromArgb(0x36, accent.R, accent.G, accent.B),
                PerimeterStart: Color.FromArgb(0x78, warmWhite.R, warmWhite.G, warmWhite.B),
                PerimeterMid: Color.FromArgb(0x52, accent.R, accent.G, accent.B),
                PerimeterEnd: Color.FromArgb(0x2C, warmWhite.R, warmWhite.G, warmWhite.B),
                DetentFlashCore: Color.FromArgb(0xFF, warmWhite.R, warmWhite.G, warmWhite.B),
                DetentFlashWing: Color.FromArgb(0xC8, accent.R, accent.G, accent.B),
                GaugeFill: accent,
                DetentHomeTick: accent);
        }

        // Dark obsidian glass: pure starlight specular crest + restrained warm/cool album-matched crystal chamfer.
        return new OpticalResizePalette(
            IsLightSurface: false,
            LuminousAccent: accent,
            SpotlightCore: Color.FromArgb(0xFA, warmWhite.R, warmWhite.G, warmWhite.B),
            SpotlightMid: Color.FromArgb(0x9E, accent.R, accent.G, accent.B),
            SpotlightEdge: Color.FromArgb(0x1E, accent.R, accent.G, accent.B),
            OuterHaloCore: Color.FromArgb(0x48, accent.R, accent.G, accent.B),
            OuterHaloEdge: Color.FromArgb(0x12, accent.R, accent.G, accent.B),
            FiligreePeak: Color.FromArgb(0xFF, warmWhite.R, warmWhite.G, warmWhite.B),
            FiligreeWing: Color.FromArgb(0xA8, accent.R, accent.G, accent.B),
            FiligreeUnderEtch: Color.FromArgb(0x32, accent.R, accent.G, accent.B),
            PerimeterStart: Color.FromArgb(0x6E, warmWhite.R, warmWhite.G, warmWhite.B),
            PerimeterMid: Color.FromArgb(0x4A, accent.R, accent.G, accent.B),
            PerimeterEnd: Color.FromArgb(0x26, warmWhite.R, warmWhite.G, warmWhite.B),
            DetentFlashCore: Color.FromArgb(0xFF, warmWhite.R, warmWhite.G, warmWhite.B),
            DetentFlashWing: Color.FromArgb(0xC6, accent.R, accent.G, accent.B),
            GaugeFill: Mix(warmWhite, accent, 0.42),
            DetentHomeTick: accent);
    }

    /// <summary>
    /// 调和专辑取色作为玻璃边缘折射色：如果原色过暗/过灰则回落到雅致的冰川蓝紫光学高光，确保浅深两态都通透高级。
    /// Harmonizes an album accent color for glass-edge optical refraction, falling back to refined glacier-iris tint if desaturated.
    /// </summary>
    internal static Color HarmonizeOpticalAccent(Color source, bool isLightSurface)
    {
        double r = source.R / 255.0;
        double g = source.G / 255.0;
        double b = source.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double chroma = max - min;

        // If album art is near-monochrome (greyscale/white/black), use refined neutral platinum/sapphire glass highlight
        if (chroma < 0.08)
        {
            return isLightSurface
                ? Color.FromRgb(0x4E, 0x72, 0xC8)
                : Color.FromRgb(0xE4, 0xEA, 0xF4);
        }

        // Preserve the album's own warm/cool hue! Never inject cold blue into warm bronze/amber/crimson albums.
        double luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        if (isLightSurface)
        {
            // Keep rich translucent prism tone on light glass (avoid muddy black or washed-out white)
            if (luma > 0.74)
                return Mix(source, Color.FromRgb(0x30, 0x36, 0x44), 0.32);
            if (luma < 0.24)
                return Mix(source, Color.FromRgb(0xFF, 0xFF, 0xFF), 0.36);
            return source;
        }

        // On dark obsidian/espresso glass, lift purely along the album's own hue toward luminous warm-neutral white
        if (luma < 0.44)
            return Mix(source, Color.FromRgb(0xFF, 0xFC, 0xF7), 0.56);
        return Mix(source, Colors.White, 0.28);
    }

    /// <summary>
    /// 创建沿边缘或圆角弧线两端柔和渐隐的光学渐变光丝画刷（Transparent → Accent → PearlescentPeak → Accent → Transparent）。
    /// Creates a tapered directional LinearGradientBrush along a corner arc or edge bar so tips fade like real specular glass reflection.
    /// </summary>
    internal static LinearGradientBrush CreateTaperedFiligreeBrush(string edge, Color peak, Color wing)
    {
        var (start, end) = edge switch
        {
            "Top" or "Bottom" => (new Point(0, 0.5), new Point(1, 0.5)),
            "Left" or "Right" => (new Point(0.5, 0), new Point(0.5, 1)),
            "TopLeft" => (new Point(0, 1), new Point(1, 0)),
            "TopRight" => (new Point(0, 0), new Point(1, 1)),
            "BottomLeft" => (new Point(1, 1), new Point(0, 0)),
            "BottomRight" => (new Point(1, 0), new Point(0, 1)),
            _ => (new Point(0, 0), new Point(1, 1))
        };

        var transparentWing = Color.FromArgb(0x00, wing.R, wing.G, wing.B);
        var brush = new LinearGradientBrush
        {
            StartPoint = start,
            EndPoint = end
        };
        brush.GradientStops.Add(new GradientStop(transparentWing, 0.00));
        brush.GradientStops.Add(new GradientStop(wing, 0.24));
        brush.GradientStops.Add(new GradientStop(peak, 0.50));
        brush.GradientStops.Add(new GradientStop(wing, 0.76));
        brush.GradientStops.Add(new GradientStop(transparentWing, 1.00));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 创建整圈玻璃边框的斜向折射流光画刷（拖拽期间轻盈环绕整张卡片）。
    /// Creates a subtle diagonal optical rim brush that wraps the glass perimeter softly during active dragging.
    /// </summary>
    internal static LinearGradientBrush CreatePerimeterRimBrush(OpticalResizePalette palette)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0.0, 0.0),
            EndPoint = new Point(1.0, 1.0)
        };
        brush.GradientStops.Add(new GradientStop(palette.PerimeterStart, 0.00));
        brush.GradientStops.Add(new GradientStop(palette.PerimeterMid, 0.36));
        brush.GradientStops.Add(new GradientStop(palette.PerimeterStart, 0.68));
        brush.GradientStops.Add(new GradientStop(palette.PerimeterEnd, 1.00));
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 创建悬浮比例胶囊的顶部受光玻璃描边画刷。
    /// Creates a top-lit specular glass border brush for the floating telemetry scale pill.
    /// </summary>
    internal static LinearGradientBrush CreatePillSpecularBorderBrush(bool isLightSurface, Color accent)
    {
        var brush = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        if (isLightSurface)
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x4A, accent.R, accent.G, accent.B), 0.55));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x28, 0x16, 0x1D, 0x2A), 1.0));
        }
        else
        {
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x46, accent.R, accent.G, accent.B), 0.55));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF), 1.0));
        }
        brush.Freeze();
        return brush;
    }

    /// <summary>
    /// 创建用于实时追踪指针的径向聚光画刷（不冻结，以便每帧零分配原地更新 Center 与 GradientOrigin）。
    /// Creates a mutable RadialGradientBrush for zero-allocation live pointer-tracking rim specular highlights.
    /// </summary>
    internal static RadialGradientBrush CreateMutableSpotlightBrush(Color core, Color mid, Color edge, double radiusX, double radiusY)
    {
        var transparentEdge = Color.FromArgb(0x00, edge.R, edge.G, edge.B);
        var brush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = radiusX,
            RadiusY = radiusY
        };
        brush.GradientStops.Add(new GradientStop(core, 0.00));
        brush.GradientStops.Add(new GradientStop(mid, 0.34));
        brush.GradientStops.Add(new GradientStop(edge, 0.70));
        brush.GradientStops.Add(new GradientStop(transparentEdge, 1.00));
        return brush;
    }

    /// <summary>
    /// 将卡片局部坐标与边缘方向归一化为 [0, 1] 边缘投影坐标，驱动玻璃边实时聚光。
    /// Maps a local pointer coordinate and active edge into normalized [0, 1] perimeter spotlight coordinates.
    /// </summary>
    internal static Point NormalizePointerToPerimeter(Point localPos, double width, double height, string edge)
    {
        double w = Math.Max(1.0, double.IsFinite(width) ? width : 1.0);
        double h = Math.Max(1.0, double.IsFinite(height) ? height : 1.0);
        double u = Math.Clamp(localPos.X / w, 0.0, 1.0);
        double v = Math.Clamp(localPos.Y / h, 0.0, 1.0);

        return edge switch
        {
            "Top" => new Point(u, 0.0),
            "Bottom" => new Point(u, 1.0),
            "Left" => new Point(0.0, v),
            "Right" => new Point(1.0, v),
            "TopLeft" => new Point(Math.Min(u, 0.14), Math.Min(v, 0.18)),
            "TopRight" => new Point(Math.Max(u, 0.86), Math.Min(v, 0.18)),
            "BottomLeft" => new Point(Math.Min(u, 0.14), Math.Max(v, 0.82)),
            "BottomRight" => new Point(Math.Max(u, 0.86), Math.Max(v, 0.82)),
            _ => new Point(u, v)
        };
    }

    /// <summary>
    /// 轻欠阻尼物理弹簧复位进度曲线（ζ ≈ 0.78，带约 1.8% 细腻玻璃回弹收束，t=0 精确为 0，t=1 精确为 1）。
    /// Lightly-underdamped physical spring curve (ζ ≈ 0.78, subtle ~1.8% tactile glass settle overshoot, exact 0 at t=0 and 1 at t=1).
    /// </summary>
    internal static double EvaluateOpticalSpringProgress(double normalizedTime)
    {
        if (!double.IsFinite(normalizedTime) || normalizedTime >= 1.0)
            return 1.0;
        if (normalizedTime <= 0.0)
            return 0.0;

        const double zeta = 0.78;
        const double omega = 10.5;
        double wd = omega * Math.Sqrt(1.0 - zeta * zeta);
        double rawAtT = 1.0 - Math.Exp(-zeta * omega * normalizedTime) *
            (Math.Cos(wd * normalizedTime) + (zeta / Math.Sqrt(1.0 - zeta * zeta)) * Math.Sin(wd * normalizedTime));

        // Normalize end residual so t=1 hits exact 1.0 without a final-frame snap
        double rawAtEnd = 1.0 - Math.Exp(-zeta * omega) *
            (Math.Cos(wd) + (zeta / Math.Sqrt(1.0 - zeta * zeta)) * Math.Sin(wd));
        return rawAtEnd > 0.0001 ? rawAtT / rawAtEnd : 1.0;
    }

    private static Color Mix(Color a, Color b, double ratio)
    {
        double t = Math.Clamp(ratio, 0.0, 1.0);
        return Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }
}
