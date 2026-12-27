using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Components;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 卡片自定义纯色主题（<see cref="PlayerVisualTheme.SolidColor"/>）的纯函数色板与明暗对比度解析器：
/// 供展开卡片、独立桌面音乐卡片与偏好面板共用，确保任意十六进制底色均自动切换高可读前景墨色并保持零着色器开销。
/// Pure palette and luminance-contrast resolver for <see cref="PlayerVisualTheme.SolidColor"/> shared by
/// the expanded panel, standalone desktop card, and preferences sheet.
/// </summary>
public static class SolidCardThemePalette
{
    /// <summary>浅底纯色卡片使用的深炭墨主前景色。 / Crisp dark ink foreground for light solid card surfaces.</summary>
    public static readonly Color LightSurfaceInk = Color.FromRgb(0x18, 0x1C, 0x24);

    /// <summary>深底纯色卡片使用的纯净白主前景色。 / Crisp white foreground for dark solid card surfaces.</summary>
    public static readonly Color DarkSurfaceInk = Colors.White;

    /// <summary>一条内置精选纯色色卡条目。 / One curated solid background swatch entry.</summary>
    /// <param name="Id">色卡唯一标识（对应本地化键后缀）。 / Unique swatch identifier matching the localization key suffix.</param>
    /// <param name="Hex">标准 <c>#RRGGBB</c> 十六进制色值。 / Canonical <c>#RRGGBB</c> hex color.</param>
    /// <param name="LocalizationKey">完整本地化键（不含 <c>Loc.</c> 前缀）。 / Localization key without the <c>Loc.</c> prefix.</param>
    public readonly record struct CuratedSwatch(string Id, string Hex, string LocalizationKey);

    /// <summary>8 款精选卡片纯色色板（深黑曜、纯粹黑、深岩灰、午夜蓝、幽林绿、醇酒红、暖炭灰、象牙白）。 / Eight curated solid background swatches.</summary>
    public static IReadOnlyList<CuratedSwatch> CuratedSwatches { get; } =
    [
        new("Obsidian", "#171B24", "Panel.Preferences.SolidColor.Swatch.Obsidian"),
        new("PureBlack", "#0C0D10", "Panel.Preferences.SolidColor.Swatch.PureBlack"),
        new("Slate", "#222938", "Panel.Preferences.SolidColor.Swatch.Slate"),
        new("Midnight", "#111C2E", "Panel.Preferences.SolidColor.Swatch.Midnight"),
        new("Forest", "#142620", "Panel.Preferences.SolidColor.Swatch.Forest"),
        new("Burgundy", "#2B1720", "Panel.Preferences.SolidColor.Swatch.Burgundy"),
        new("WarmGray", "#2B2927", "Panel.Preferences.SolidColor.Swatch.WarmGray"),
        new("Ivory", "#F2F4F8", "Panel.Preferences.SolidColor.Swatch.Ivory")
    ];

    /// <summary>
    /// 归一化自定义纯色十六进制字符串为标准 <c>#RRGGBB</c>；非法或空值自动回退默认色 <c>#171B24</c>。
    /// Normalizes a custom solid hex color to canonical <c>#RRGGBB</c>, falling back to <c>#171B24</c>.
    /// </summary>
    public static string NormalizeHex(string? rawHex) =>
        ColorHex.TryParse(rawHex, out var parsed)
            ? ColorHex.Format(parsed)
            : FullPanelPresentationSettings.DefaultSolidBackgroundColorHex;

    /// <summary>
    /// 解析自定义纯色底色（始终不透明），无效输入回退默认黑曜石底色 <c>#171B24</c>。
    /// Parses a custom solid background color as opaque RGB, falling back to <c>#171B24</c>.
    /// </summary>
    public static Color ParseSolidColor(string? rawHex)
    {
        if (ColorHex.TryParse(rawHex, out var parsed))
            return Color.FromRgb(parsed.R, parsed.G, parsed.B);

        return ColorHex.TryParse(FullPanelPresentationSettings.DefaultSolidBackgroundColorHex, out var fallback)
            ? Color.FromRgb(fallback.R, fallback.G, fallback.B)
            : Color.FromRgb(0x17, 0x1B, 0x24);
    }

    /// <summary>
    /// 从专辑色场结果中提炼纯净无杂光的单色底面：浅纸封面柔和提亮至通透画廊纸白（补偿去掉环境光球后的明度落差），
    /// 深色与彩色封面直接取 OKLCH 校准后的专辑主色域底色，呈现干净克制的「一曲一纯色」。
    /// Extracts a single museum-grade flat pigment from an album color field: lifts light paper sleeves
    /// to airy gallery alabaster (compensating for the absence of ambient orbs) and preserves calibrated
    /// velvety OKLCH tones for dark and chromatic sleeves.
    /// </summary>
    public static Color DeriveAlbumSolidSurface(PanelColorFieldPolicy.ColorFieldPalette albumField)
    {
        if (albumField.IsLightSurface)
        {
            var ok = OklchColor.FromColor(albumField.FieldMid);
            double lightL = Math.Clamp(ok.L + 0.068, 0.875, 0.935);
            double lightC = Math.Min(ok.C * 0.78, 0.045);
            return new OklchColor(lightL, lightC, ok.H).ToColor();
        }

        return Color.FromRgb(albumField.FieldMid.R, albumField.FieldMid.G, albumField.FieldMid.B);
    }

    /// <summary>
    /// 解析纯色主题当前实际生效的单色底面：当 <see cref="FullPanelPresentationSettings.SolidFollowArtwork"/> 开启且存在专辑封面时，
    /// 按封面实时提取纯净单色（支持柔和配色衰减）；否则使用 <see cref="FullPanelPresentationSettings.SolidBackgroundColor"/>。
    /// Resolves the effective solid card surface color for the active artwork and presentation preferences.
    /// </summary>
    public static Color ResolveEffectiveSolidColor(
        ImageSource? artwork,
        FullPanelPresentationSettings preferences,
        bool useFocusPalette = false)
    {
        if (preferences.SolidFollowArtwork && artwork is not null)
        {
            var fallback = PanelArtworkPalettePolicy.Resolve(artwork);
            var albumField = PanelColorFieldPolicy.Resolve(
                artwork,
                fallback.Accent,
                fallback.Highlight,
                followArtwork: true,
                useAlbumLights: true);
            if (useFocusPalette)
                albumField = PanelColorFieldPolicy.Soften(albumField);
            return DeriveAlbumSolidSurface(albumField);
        }

        return ParseSolidColor(preferences.SolidBackgroundColor);
    }

    /// <summary>
    /// 按 WCAG 2.1 sRGB 定义计算相对亮度（范围 [0, 1]）。
    /// Computes WCAG 2.1 sRGB relative luminance in [0, 1].
    /// </summary>
    public static double ComputeRelativeLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
    }

    /// <summary>
    /// 判断纯色底面是否应使用浅色表面模式（深墨前景 <c>#181C24</c>）：直接比较深炭墨与纯白对底色的 WCAG 对比度，
    /// 保证 24-bit sRGB 全色域内每个颜色都落在更高对比度一侧。
    /// Classifies whether a solid background should use light-surface dark ink (<c>#181C24</c>) by picking
    /// whichever ink yields strictly higher WCAG contrast against the surface.
    /// </summary>
    public static bool IsLightSurface(Color background)
    {
        var opaque = Color.FromRgb(background.R, background.G, background.B);
        return ComputeRelativeLuminance(opaque) >= .179;
    }

    /// <summary>返回适合当前纯色底面的主前景色（深墨 <c>#181C24</c> 或纯白 <c>#FFFFFF</c>）。 / Returns the primary foreground ink for the solid surface.</summary>
    public static Color ResolvePrimaryInk(Color background) =>
        ContrastInk(IsLightSurface(background) ? LightSurfaceInk : DarkSurfaceInk, background);

    internal static Color ContrastInk(Color ink, Color surface, double required = 4.5)
    {
        bool Readable(Color candidate) => PanelArtworkPalettePolicy.ContrastRatio(
            CapsuleContrastPolicy.Composite(candidate, surface), surface) >= required;
        if (Readable(ink)) return ink;
        var opaque = Color.FromRgb(ink.R, ink.G, ink.B);
        if (!Readable(opaque))
            opaque = ComputeRelativeLuminance(surface) >= .179 ? Colors.Black : Colors.White;
        int lo = ink.A, hi = 255;
        while (lo < hi)
        {
            int alpha = (lo + hi) / 2;
            if (Readable(Color.FromArgb((byte)alpha, opaque.R, opaque.G, opaque.B))) hi = alpha;
            else lo = alpha + 1;
        }
        return Color.FromArgb((byte)lo, opaque.R, opaque.G, opaque.B);
    }

    internal static double MinimumTextOpacity(Color ink, Color surface)
    {
        var minimum = ContrastInk(Color.FromArgb(0, ink.R, ink.G, ink.B), surface);
        return Math.Clamp(minimum.A / (double)Math.Max(1, (int)ink.A), 0, 1);
    }

    internal static PanelColorFieldPolicy.ColorFieldPalette SystemPalette()
    {
        var surface = System.Windows.SystemColors.WindowColor;
        var ink = System.Windows.SystemColors.WindowTextColor;
        var field = BuildColorFieldPalette(surface, false, true);
        return field with
        {
            DockInk = ink, DockInkStrong = ink, LyricSung = ink, LyricUnsung = ink, LyricPeak = ink,
            LyricContext = ink, OrbButtonInk = ink, ProgressTip = ink, ProgressTail = ink,
            HeartActive = ink, CardBorder = ink, DockBorder = ink, LyricHalo = Colors.Transparent,
            DockHover = Colors.Transparent, OuterAura = Colors.Transparent
        };
    }

    /// <summary>
    /// 为纯色背景构建完整的卡片配色（底色平直纯净无杂光，歌词、图标、播放按钮与进度条自动按明暗对比度适配）。
    /// Builds a complete card palette for a custom solid color background with automatic light/dark contrast adaptation.
    /// </summary>
    public static PanelColorFieldPolicy.ColorFieldPalette BuildColorFieldPalette(string? rawHex) =>
        BuildColorFieldPalette(ParseSolidColor(rawHex));

    /// <inheritdoc cref="BuildColorFieldPalette(string?)"/>
    public static PanelColorFieldPolicy.ColorFieldPalette BuildColorFieldPalette(Color solidColor) =>
        BuildColorFieldPalette(solidColor, fromArtwork: false, highContrast: false);

    internal static PanelColorFieldPolicy.ColorFieldPalette BuildColorFieldPalette(
        Color solidColor, bool fromArtwork, bool highContrast)
    {
        // Only exact user grays opt into neutral ink. Preserve even a one-channel tint and album-derived colors.
        bool neutral = !fromArtwork && !highContrast && solidColor.R == solidColor.G && solidColor.G == solidColor.B;
        static Color Gray(byte level, byte alpha = 255) => Color.FromArgb(alpha, level, level, level);
        var surface = Color.FromRgb(solidColor.R, solidColor.G, solidColor.B);
        bool light = IsLightSurface(surface);
        var ok = OklchColor.FromColor(surface);
        bool chromatic = ok.C >= 0.024;

        if (light)
        {
            var ink = ContrastInk(neutral ? Gray(0x1B) : LightSurfaceInk, surface);
            var accentDark = chromatic
                ? new OklchColor(0.28, Math.Min(0.11, ok.C * 1.15), ok.H).ToColor()
                : neutral ? Gray(0x30) : Color.FromRgb(0x28, 0x30, 0x3E);
            if (PanelArtworkPalettePolicy.ContrastRatio(accentDark, surface) < 5.0)
                accentDark = ink;

            var trackAlpha = PanelArtworkPalettePolicy.ContrastRatio(LightSurfaceInk, surface) >= 10.0 ? (byte)0x22 : (byte)0x2E;
            var outerAura = Color.FromArgb(0x26, ink.R, ink.G, ink.B);
            return new PanelColorFieldPolicy.ColorFieldPalette(
                IsLightSurface: true,
                FieldStart: surface,
                FieldMid: surface,
                FieldEnd: surface,
                SeamColor: surface,
                Orb1Core: surface,
                Orb2Core: surface,
                Orb3Core: surface,
                OuterAura: outerAura,
                CardBorder: outerAura,
                CardTopSheen: Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
                LyricSung: ink,
                LyricPeak: accentDark,
                LyricUnsung: ContrastInk(Color.FromArgb(0x7C, ink.R, ink.G, ink.B), surface, 3),
                LyricContext: ContrastInk(neutral ? Gray(0x23, 0xB4) : Color.FromArgb(0xB4, 0x1E, 0x23, 0x2D), surface),
                LyricHalo: Color.FromArgb(0x20, accentDark.R, accentDark.G, accentDark.B),
                DockBackground: Color.FromArgb(0x00, surface.R, surface.G, surface.B),
                DockBorder: Color.FromArgb(0x20, ink.R, ink.G, ink.B),
                DockInk: ContrastInk(Color.FromArgb(0xCC, ink.R, ink.G, ink.B), surface),
                DockInkStrong: ink,
                DockHover: Color.FromArgb(0x16, ink.R, ink.G, ink.B),
                OrbButtonStart: Color.FromArgb(0x18, ink.R, ink.G, ink.B),
                OrbButtonEnd: Color.FromArgb(0x0E, ink.R, ink.G, ink.B),
                OrbButtonBorder: Color.FromArgb(0x28, ink.R, ink.G, ink.B),
                OrbButtonInk: ink,
                ProgressTrack: Color.FromArgb(trackAlpha, ink.R, ink.G, ink.B),
                ProgressTail: ContrastInk(Color.FromArgb(0xCC, accentDark.R, accentDark.G, accentDark.B), surface),
                ProgressTip: ink,
                ProgressGlow: Color.FromArgb(0x36, accentDark.R, accentDark.G, accentDark.B),
                HeartActive: neutral ? ink : ContrastInk(Color.FromRgb(0xD9, 0x3F, 0x4C), surface))
                { UsesNeutralSolidInk = neutral };
        }

        var whiteInk = ContrastInk(DarkSurfaceInk, surface);
        var softPeak = chromatic
            ? new OklchColor(0.92, Math.Min(0.065, ok.C * 0.72), ok.H).ToColor()
            : neutral ? Gray(0xF4) : Color.FromRgb(0xF0, 0xF4, 0xFC);
        if (PanelArtworkPalettePolicy.ContrastRatio(softPeak, surface) < 6.0)
            softPeak = whiteInk;

        var dockSoft = chromatic
            ? new OklchColor(0.92, Math.Min(0.025, ok.C * 0.35), ok.H).ToColor()
            : neutral ? Gray(0xF0) : Color.FromRgb(0xEA, 0xF0, 0xFA);
        var auraTint = chromatic
            ? new OklchColor(Math.Clamp(ok.L + 0.14, 0.24, 0.44), Math.Min(0.09, ok.C * 0.85), ok.H).ToColor()
            : neutral ? Gray(0x40) : Color.FromRgb(0x36, 0x40, 0x52);

        return new PanelColorFieldPolicy.ColorFieldPalette(
            IsLightSurface: false,
            FieldStart: surface,
            FieldMid: surface,
            FieldEnd: surface,
            SeamColor: surface,
            Orb1Core: surface,
            Orb2Core: surface,
            Orb3Core: surface,
            OuterAura: Color.FromArgb(0x3E, auraTint.R, auraTint.G, auraTint.B),
            CardBorder: Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF),
            CardTopSheen: Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF),
            LyricSung: whiteInk,
            LyricPeak: softPeak,
            LyricUnsung: ContrastInk(Color.FromArgb(0x96, dockSoft.R, dockSoft.G, dockSoft.B), surface, 3),
            LyricContext: ContrastInk(Color.FromArgb(0xE6, dockSoft.R, dockSoft.G, dockSoft.B), surface),
            LyricHalo: Color.FromArgb(0x3C, softPeak.R, softPeak.G, softPeak.B),
            DockBackground: Color.FromArgb(0x00, surface.R, surface.G, surface.B),
            DockBorder: Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF),
            DockInk: ContrastInk(Color.FromArgb(0xDC, dockSoft.R, dockSoft.G, dockSoft.B), surface),
            DockInkStrong: whiteInk,
            DockHover: Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF),
            OrbButtonStart: Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF),
            OrbButtonEnd: Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF),
            OrbButtonBorder: Color.FromArgb(0x3C, 0xFF, 0xFF, 0xFF),
            OrbButtonInk: whiteInk,
            ProgressTrack: Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
            ProgressTail: ContrastInk(Color.FromArgb(0xCC, softPeak.R, softPeak.G, softPeak.B), surface),
            ProgressTip: whiteInk,
            ProgressGlow: Color.FromArgb(0x64, softPeak.R, softPeak.G, softPeak.B),
            HeartActive: neutral ? whiteInk : ContrastInk(Color.FromRgb(0xF5, 0x67, 0x76), surface))
            { UsesNeutralSolidInk = neutral };
    }
}

internal static partial class SettingsGlassPalette
{
    internal readonly record struct SurfaceTheme(Color Surface, Color Accent, bool IsDark, bool IsLightCard);

    // Per-hue OKLCH anchors covering crimson, orange, gold, chartreuse, emerald, cyan, azure, cobalt, violet, and rose.
    private static readonly double[] GlassHueAnchors = [15, 48, 82, 118, 152, 195, 238, 268, 305, 345];
    private static readonly double[] LightSurfaceL = [0.868, 0.884, 0.902, 0.896, 0.882, 0.880, 0.872, 0.868, 0.870, 0.870];
    private static readonly double[] LightSurfaceC = [0.058, 0.052, 0.050, 0.044, 0.048, 0.048, 0.054, 0.058, 0.056, 0.058];
    private static readonly double[] LightAccentL = [0.420, 0.440, 0.455, 0.440, 0.425, 0.430, 0.430, 0.420, 0.420, 0.425];
    private static readonly double[] LightAccentC = [0.130, 0.116, 0.106, 0.100, 0.108, 0.096, 0.118, 0.126, 0.124, 0.128];

    // Dark glass keeps airy lightness and tightly curbs warm orange/gold/olive chroma (35°–140°) so smoked glass
    // never turns into heavy murky brown or khaki mud; album warmth shines through the luminous accent and top-left aura.
    private static readonly double[] DarkSurfaceL = [0.278, 0.284, 0.288, 0.280, 0.278, 0.282, 0.278, 0.276, 0.278, 0.278];
    private static readonly double[] DarkSurfaceC = [0.034, 0.024, 0.020, 0.021, 0.026, 0.032, 0.038, 0.040, 0.038, 0.034];
    private static readonly double[] DarkAccentL = [0.760, 0.805, 0.840, 0.815, 0.785, 0.795, 0.775, 0.765, 0.775, 0.765];
    private static readonly double[] DarkAccentC = [0.126, 0.112, 0.092, 0.096, 0.108, 0.104, 0.118, 0.122, 0.122, 0.124];

    /// <summary>
    /// Curates an ultra-clean subtle tint for solid SettingsWindow surfaces: keeps cool/rose hues crisp while
    /// steering muddy yellow/gold/olive (55°–142°) into refined neutral stone or sage-slate so large surfaces never look dirty.
    /// </summary>
    private static OklchColor CurateWorkspaceTint(OklchColor dye, bool dark)
    {
        if (dye.C <= 0.005)
            return new OklchColor(dark ? 0.18 : 0.96, 0, dye.H);

        double h = ((dye.H % 360.0) + 360.0) % 360.0;
        double curatedH = h;
        double maxC;

        if (h >= 65.0 && h < 108.0)
        {
            // Yellow / gold: nudge gently toward clean warm alabaster/stone and keep whisper-low chroma so it never turns murky mustard.
            curatedH = Lerp(52.0, 44.0, (h - 65.0) / 43.0);
            maxC = dark ? 0.0032 : 0.0045;
        }
        else if (h >= 108.0 && h < 145.0)
        {
            // Chartreuse / olive: shift toward crisp architectural sage-slate.
            curatedH = Lerp(162.0, 152.0, (h - 108.0) / 37.0);
            maxC = dark ? 0.0045 : 0.0055;
        }
        else if (h >= 34.0 && h < 65.0)
        {
            // Warm orange / terracotta: refined neutral charcoal-graphite / warm alabaster, never muddy brown.
            maxC = dark ? 0.0035 : 0.0050;
        }
        else if (h >= 195.0 && h < 315.0)
        {
            // Cyan / azure / cobalt / violet: crisp graphite-slate / cool porcelain.
            maxC = dark ? 0.0082 : 0.0068;
        }
        else
        {
            // Crimson / rose / emerald: restrained architectural graphite tint.
            maxC = dark ? 0.0058 : 0.0060;
        }

        double strength = Math.Clamp((dye.C - 0.005) / 0.025, 0, 1);
        return new OklchColor(dark ? 0.18 : 0.96, maxC * strength, curatedH);
    }

    private static Color OklchWithAlpha(double l, double c, double h, byte alpha = 255)
    {
        var color = new OklchColor(l, Math.Min(c, OklchColor.MaxSrgbChroma(l, h) * 0.95), h).ToColor();
        color.A = alpha;
        return color;
    }

    private static Brush SolidOklch(double l, double c, double h, byte alpha = 255) =>
        Frozen(new SolidColorBrush(OklchWithAlpha(l, c, h, alpha)));

    // Called on the WPF dispatcher when the cover, material, or theme changes.
    private static (ImageSource? Art, PlayerVisualTheme Theme, bool Follow, string? First, string? Ground, string? Crest, double Scale, bool Focus, bool Dark, Color Detail)? _lastThemeSource;
    private static SurfaceTheme _cachedTheme;

    internal static (Color Surface, Color Accent) ResolvePopupColors(ImageSource? artwork)
    {
        var resolved = ResolveSurfaceTheme(artwork, followCardPolarity: false);
        return (resolved.Surface, resolved.Accent);
    }

    internal static SurfaceTheme ResolveSurfaceTheme(ImageSource? artwork, bool followCardPolarity)
    {
        var preferences = SettingsManager.Current.FullPanelPresentation;
        var theme = preferences.VisualTheme;
        var material = preferences.GetMaterial();
        bool isSolidTheme = theme == PlayerVisualTheme.SolidColor;
        bool follow = !isSolidTheme && (theme == PlayerVisualTheme.Default || material.FollowArtwork);

        Color? coverAccent = follow && artwork is not null ? PanelArtworkPalettePolicy.Resolve(artwork).Accent : null;
        bool isLightCard = false;
        string? solidHex = null;
        Color pigment, detail;

        if (isSolidTheme)
        {
            var solidColor = SolidCardThemePalette.ResolveEffectiveSolidColor(
                artwork,
                preferences,
                preferences.UseFocusPalette && !SystemParameters.HighContrast);
            solidHex = ColorHex.Format(solidColor);
            isLightCard = SolidCardThemePalette.IsLightSurface(solidColor);
            pigment = solidColor;
            detail = solidColor;
        }
        else if (theme == PlayerVisualTheme.Default)
        {
            if (artwork is null)
            {
                pigment = Colors.Silver;
                detail = Colors.Silver;
            }
            else
            {
                var field = PanelColorFieldPolicy.Resolve(artwork, coverAccent ?? Colors.Silver);
                isLightCard = field.IsLightSurface;
                if (isLightCard)
                {
                    var paperOk = OklchColor.FromColor(field.FieldMid);
                    var accentOk = coverAccent is { } ca ? OklchColor.FromColor(ca) : default;
                    if (paperOk.C >= 0.018)
                    {
                        pigment = field.FieldMid;
                        detail = accentOk.C >= 0.032 ? coverAccent!.Value : field.FieldMid;
                    }
                    else if (coverAccent is { } ca2 && accentOk.C >= 0.035)
                    {
                        // Bright paper covers echo a delicate hint of their genuine graphic accent.
                        pigment = new OklchColor(0.84, Math.Min(0.05, accentOk.C * 0.45), accentOk.H).ToColor();
                        detail = ca2;
                    }
                    else
                    {
                        pigment = field.FieldMid;
                        detail = field.FieldMid;
                    }
                }
                else
                {
                    pigment = field.FieldMid;
                    detail = field.FieldMid;
                }
            }
        }
        else
        {
            (pigment, detail) = GradFlowSurface.ResolveSettingsPigments(theme, material, coverAccent);
        }

        bool isDark = followCardPolarity
            ? ResolveCardPopupDarkMode(isLightCard)
            : ResolveAppDarkMode();

        // Keep the artwork surface; only replace the accent. Manual materials own both.
        if (follow && !BitmapHelper.UseAlbumArtAsAccentColor)
            detail = ConfiguredAccent();
        var sourceKey = isSolidTheme
            ? (preferences.SolidFollowArtwork ? artwork : null, theme, preferences.SolidFollowArtwork, solidHex, (string?)null, (string?)null, 1d, preferences.UseFocusPalette, isDark, detail)
            : (follow ? artwork : null, theme, follow, follow ? null : material.Color1,
                follow ? null : material.Color2, follow ? null : material.Color3,
                theme == PlayerVisualTheme.Default ? 1 : material.Scale, preferences.UseFocusPalette, isDark, detail);
        if (_lastThemeSource == sourceKey)
            return _cachedTheme;

        var surface = TransposeSurface(pigment, isDark, preferences.UseFocusPalette);
        var accent = TransposeAccent(detail, isDark, preferences.UseFocusPalette);

        _lastThemeSource = sourceKey;
        return _cachedTheme = new SurfaceTheme(surface, accent, isDark, isLightCard);
    }

    private static Color TransposeSurface(Color input, bool dark, bool focus)
    {
        var dye = OklchColor.FromColor(input);
        double intensity = ComputeHueIntensity(dye, focus);
        double targetL = SampleHueCurve(dye.H, dark ? DarkSurfaceL : LightSurfaceL);
        double maxC = SampleHueCurve(dye.H, dark ? DarkSurfaceC : LightSurfaceC);
        if (intensity <= 0.001)
            return new OklchColor(dark ? 0.215 : 0.905, 0, dye.H).ToColor();

        double l = Lerp(dark ? 0.215 : 0.905, targetL, Math.Min(1, intensity * 1.15));
        return new OklchColor(l, maxC * intensity, dye.H).ToColor();
    }

    private static Color TransposeAccent(Color input, bool dark, bool focus)
    {
        var dye = OklchColor.FromColor(input);
        double intensity = ComputeHueIntensity(dye, focus);
        if (intensity <= 0.001)
            return new OklchColor(dark ? 0.795 : 0.340, 0, dye.H).ToColor();

        double targetL = SampleHueCurve(dye.H, dark ? DarkAccentL : LightAccentL);
        double maxC = SampleHueCurve(dye.H, dark ? DarkAccentC : LightAccentC);
        return new OklchColor(targetL, maxC * intensity, dye.H).ToColor();
    }

    private static double ComputeHueIntensity(OklchColor dye, bool focus)
    {
        double gamut = OklchColor.MaxSrgbChroma(dye.L, dye.H);
        double saturation = gamut > 0.001 ? Math.Clamp(dye.C / gamut, 0, 1) : 0;
        double gate = Math.Clamp((dye.C - 0.006) / 0.018, 0, 1);
        double focusFactor = focus ? 0.52 : 1.0;
        return saturation * gate * focusFactor;
    }

    internal static void ApplyPanelPreferences(ResourceDictionary palette, SurfaceTheme theme, bool highContrast)
    {
        Apply(palette, theme.IsDark, theme.Accent, highContrast);
        ApplyPopup(palette, theme.Surface, theme.Accent, theme.IsDark, highContrast);
        ApplyPopupControls(palette, theme.Surface, theme.Accent, theme.IsDark, highContrast);

        if (highContrast)
        {
            // Checked labels sit directly on the sheet. Only the sliding indicator uses HighlightText.
            palette["AfSettingsSelectedTextBrush"] = SystemColors.WindowTextBrush;
            palette["AfPanelSheetRimBrush"] = SystemColors.WindowTextBrush;
            palette["AfPanelHeaderAuraBrush"] = Brushes.Transparent;
            palette["AfPanelRecessedBrush"] = SystemColors.ControlBrush;
            palette["AfPanelHairlineBrush"] = SystemColors.GrayTextBrush;
            palette["AfPanelSelectedPillBrush"] = SystemColors.HighlightBrush;
            palette["AfPanelActivePillInkBrush"] = SystemColors.HighlightTextBrush;
            palette["AfPanelThemeCardSelectedBrush"] = SystemColors.WindowBrush;
            palette["AfPanelThemeCardRimBrush"] = SystemColors.HighlightBrush;
            palette["AfPanelPrimaryButtonFillBrush"] = SystemColors.HighlightBrush;
            palette["AfPanelPrimaryButtonHoverBrush"] = SystemColors.HighlightBrush;
            palette["AfPanelPrimaryButtonPressedBrush"] = SystemColors.HighlightBrush;
            palette["AfPanelAccentRimBrush"] = SystemColors.HighlightBrush;
            palette["AfPanelAccentWashBrush"] = Brushes.Transparent;
            palette["AfPanelAccentBadgeBgBrush"] = SystemColors.HighlightBrush;
            palette["AfPanelSliderFillBrush"] = SystemColors.HighlightBrush;
            palette["AfPanelControlTopSheenBrush"] = Brushes.Transparent;
            palette["AfPanelGhostFillBrush"] = SystemColors.ControlBrush;
            palette["AfPanelGhostHoverBrush"] = SystemColors.HighlightBrush;
            palette["AfPanelChipCheckInkBrush"] = SystemColors.HighlightTextBrush;
            return;
        }

        palette["AfSettingsActionInkBrush"] = theme.IsDark ? PearlSolid("#F4F4F4") : PearlSolid("#141414");
        palette["AfSettingsActionKnobBrush"] = theme.IsDark ? PearlSolid("#090909") : Brushes.White;
        if (!theme.IsDark)
        {
            // Neutral surfaces keep the artwork out of control labels and switch states.
            var lightGround = PearlSolid("#F8F8F8");
            var lightChamber = PearlSolid("#E9E9E9");
            var lightRecessed = PearlSolid("#E4E4E4");
            var lightControlIdle = PearlSolid("#FFFFFF");
            var lightControlHover = PearlSolid("#F0F0F0");
            var lightPrimaryFill = PearlSolid("#111111");

            palette["AfSettingsMenuSurfaceBrush"] = palette["AfSettingsPlayerMenuSurfaceBrush"] = lightGround;
            palette["AfSettingsPopupBrush"] = palette["AppMenuBackgroundBrush"] = palette["ContextMenuBackground"] = lightGround;
            palette["AfSettingsWellBrush"] = lightChamber;
            palette["AfPanelRecessedBrush"] = palette["AfSettingsSwitchOffFillBrush"] = lightRecessed;

            palette["AfSettingsControlFillBrush"] = palette["AfSettingsButtonFillBrush"] = palette["AfSettingsPopupControlFillBrush"] = lightControlIdle;
            palette["AfSettingsControlHoverBrush"] = palette["AfSettingsButtonHoverBrush"] = palette["AfSettingsPopupControlHoverBrush"] = lightControlHover;
            palette["AfSettingsControlPressedBrush"] = PearlSolid("#DFDFDF");

            palette["AfSettingsSelectedTextBrush"] = palette["AfSettingsPopupHoverTextBrush"] = lightPrimaryFill;
            palette["AfSettingsPrimaryTextBrush"] = palette["AfSettingsPopupTextBrush"] = PearlSolid("#181818");
            palette["AfSettingsMutedTextBrush"] = palette["AfSettingsPopupMutedTextBrush"] = PearlSolid("#545454");
            palette["AfSettingsSubtleTextBrush"] = PearlSolid("#666666");

            palette["AfSettingsPopupAccentBrush"] = palette["AfSettingsAccentIndicatorBrush"] = lightPrimaryFill;
            palette["AfPanelSheetRimBrush"] = PearlSolid("#D7D7D7");
            palette["AfSettingsPopupRimBrush"] = PearlSolid("#D4D4D4");
            palette["AfPanelHeaderAuraBrush"] = Brushes.Transparent;
            palette["AfPanelControlTopSheenBrush"] = Brushes.Transparent;
            palette["AfPanelAccentWashBrush"] = Brushes.Transparent;
            palette["AfSettingsPopupSheenBrush"] = Brushes.Transparent;
            palette["AfSettingsSelectionSheenBrush"] = Brushes.Transparent;

            palette["AfPanelHairlineBrush"] = PearlSolid("#DFDFDF");
            palette["AfSettingsPopupDividerBrush"] = palette["AfSettingsDividerBrush"] = PearlSolid("#E2E2E2");
            palette["AfSettingsButtonStrokeBrush"] = palette["AfSettingsStrokeBrush"] = PearlSolid("#D6D6D6");
            palette["AfSettingsButtonHoverStrokeBrush"] = palette["AfSettingsStrokeHoverBrush"] = PearlSolid("#B8B8B8");
            palette["AfSettingsHoverBrush"] = PearlSolid("#EDEDED");

            palette["AfSettingsSelectionBrush"] = lightPrimaryFill;
            palette["AfPanelSelectedPillBrush"] = lightControlIdle;
            palette["AfPanelActivePillInkBrush"] = lightPrimaryFill;
            palette["AfSettingsSelectionHoverBrush"] = PearlSolid("#242424");
            palette["AfPanelThemeCardSelectedBrush"] = PearlSolid("#FFFFFF");
            palette["AfPanelThemeCardRimBrush"] = PearlSolid("#C7C7C7");
            palette["AfPanelPrimaryButtonFillBrush"] = lightPrimaryFill;
            palette["AfPanelPrimaryButtonHoverBrush"] = PearlSolid("#242424");
            palette["AfPanelPrimaryButtonPressedBrush"] = PearlSolid("#090909");
            palette["AfPanelAccentRimBrush"] = PearlSolid("#9C9C9C");
            palette["AfPanelAccentBadgeBgBrush"] = lightPrimaryFill;
            palette["AfPanelChipCheckInkBrush"] = PearlSolid("#FAFAFA");

            palette["AfSettingsPopupSelectedBrush"] = PearlSolid("#DFDFDF");
            palette["AfSettingsPopupSelectedHoverBrush"] = PearlSolid("#DADADA");
            palette["AfSettingsPopupHoverBrush"] = PearlSolid("#EFEFEF");

            palette["AfPanelSliderFillBrush"] = palette["AfSettingsSliderFillBrush"] = PearlSolid("#141414");
            palette["AfSettingsSliderTrackBrush"] = PearlSolid("#D4D4D4");
            palette["AfSettingsSliderThumbFillBrush"] = PearlSolid("#111111");
            palette["AfSettingsSliderThumbStrokeBrush"] = PearlSolid("#FFFFFF");
            palette["AfSettingsSwitchOutlineBrush"] = PearlSolid("#BBBBBB");
            palette["AfSettingsSwitchFillBrush"] = palette["AfSettingsActionInkBrush"];
            palette["AfSettingsSwitchOnStrokeBrush"] = palette["AfSettingsActionInkBrush"];
            palette["AfSettingsSwitchKnobOffBrush"] = PearlSolid("#717171");
            palette["AfSettingsSwitchKnobOnBrush"] = PearlSolid("#FFFFFF");
            palette["AfSettingsFocusBrush"] = PearlSolid("#6C6C6C");
            palette["AfSettingsScrollThumbBrush"] = PearlSolid("#C8C8C8");
            palette["AfSettingsScrollThumbHoverBrush"] = PearlSolid("#A8A8A8");
            palette["AfPanelGhostFillBrush"] = PearlSolid("#ECECEC");
            palette["AfPanelGhostHoverBrush"] = PearlSolid("#E1E1E1");
            return;
        }

        // Dry Matte Cool-Zinc Monochrome (SolidColorBrush only, B >= R, zero gloss, zero gradients, zero yellow).
        var ground = PearlSolid("#090909");
        var recessed = PearlSolid("#0D0D0D");
        var chamber = PearlSolid("#141414");
        var controlIdle = PearlSolid("#161616");
        var controlHover = PearlSolid("#252525");
        var controlPressed = PearlSolid("#121212");
        var crispWhite = PearlSolid("#F4F4F4");
        var jetBlack = PearlSolid("#090909");

        palette["AfSettingsMenuSurfaceBrush"] = palette["AfSettingsPlayerMenuSurfaceBrush"] = ground;
        palette["AfSettingsPopupBrush"] = palette["AppMenuBackgroundBrush"] = palette["ContextMenuBackground"] = ground;
        palette["AfSettingsWellBrush"] = chamber;
        palette["AfPanelRecessedBrush"] = recessed;

        palette["AfSettingsControlFillBrush"] = palette["AfSettingsButtonFillBrush"] = palette["AfSettingsPopupControlFillBrush"] = controlIdle;
        palette["AfSettingsControlHoverBrush"] = palette["AfSettingsButtonHoverBrush"] = palette["AfSettingsPopupControlHoverBrush"] = controlHover;
        palette["AfSettingsControlPressedBrush"] = controlPressed;

        // Raised graphite selection keeps the primary action distinct from persistent choices.
        palette["AfSettingsSelectionBrush"] = crispWhite;
        palette["AfPanelSelectedPillBrush"] = PearlSolid("#262626");
        palette["AfPanelActivePillInkBrush"] = PearlSolid("#FCFCFC");
        palette["AfSettingsSelectionHoverBrush"] = PearlSolid("#FFFFFF");
        palette["AfPanelPrimaryButtonFillBrush"] = crispWhite;
        palette["AfPanelPrimaryButtonHoverBrush"] = PearlSolid("#FFFFFF");
        palette["AfPanelPrimaryButtonPressedBrush"] = PearlSolid("#D8D8D8");

        // Dry matte selected visual-design card + machined cool-platinum rim
        palette["AfPanelThemeCardSelectedBrush"] = PearlSolid("#1E1E1E");
        palette["AfPanelThemeCardRimBrush"] = PearlSolid("#505050");

        // Dropdown menu states
        palette["AfSettingsPopupSelectedBrush"] = PearlSolid("#202020");
        palette["AfSettingsPopupSelectedHoverBrush"] = PearlSolid("#292929");
        palette["AfSettingsPopupHoverBrush"] = PearlSolid("#1B1B1B");

        // Zero oil / zero sheen / zero aura
        palette["AfPanelHeaderAuraBrush"] = Brushes.Transparent;
        palette["AfPanelControlTopSheenBrush"] = Brushes.Transparent;
        palette["AfPanelAccentWashBrush"] = Brushes.Transparent;
        palette["AfSettingsPopupSheenBrush"] = Brushes.Transparent;
        palette["AfSettingsSelectionSheenBrush"] = Brushes.Transparent;

        // Uniform dry matte borders
        palette["AfPanelSheetRimBrush"] = PearlSolid("#252525");
        palette["AfSettingsPopupRimBrush"] = PearlSolid("#282828");
        palette["AfPanelHairlineBrush"] = PearlSolid("#1F1F1F");
        palette["AfSettingsPopupDividerBrush"] = palette["AfSettingsDividerBrush"] = PearlSolid("#1D1D1D");
        palette["AfSettingsButtonStrokeBrush"] = palette["AfSettingsStrokeBrush"] = PearlSolid("#292929");
        palette["AfSettingsButtonHoverStrokeBrush"] = palette["AfSettingsStrokeHoverBrush"] = PearlSolid("#3E3E3E");
        palette["AfPanelAccentRimBrush"] = PearlSolid("#464646");
        palette["AfSettingsHoverBrush"] = PearlSolid("#191919");
        palette["AfPanelGhostFillBrush"] = PearlSolid("#141414");
        palette["AfPanelGhostHoverBrush"] = PearlSolid("#1E1E1E");

        // Neutral ink hierarchy
        palette["AfSettingsSelectedTextBrush"] = palette["AfSettingsPopupHoverTextBrush"] = PearlSolid("#FAFAFA");
        palette["AfSettingsPrimaryTextBrush"] = palette["AfSettingsPopupTextBrush"] = PearlSolid("#E4E4E4");
        palette["AfSettingsMutedTextBrush"] = palette["AfSettingsPopupMutedTextBrush"] = PearlSolid("#A3A3A3");
        palette["AfSettingsSubtleTextBrush"] = PearlSolid("#909090");

        // Solid monochrome switches, sliders, badges, focus & scrollbar
        palette["AfSettingsPopupAccentBrush"] = palette["AfSettingsAccentIndicatorBrush"] = crispWhite;
        palette["AfPanelAccentBadgeBgBrush"] = crispWhite;
        palette["AfPanelChipCheckInkBrush"] = jetBlack;

        palette["AfSettingsSwitchOffFillBrush"] = recessed;
        palette["AfSettingsSwitchOutlineBrush"] = PearlSolid("#323232");
        palette["AfSettingsSwitchFillBrush"] = palette["AfSettingsActionInkBrush"];
        palette["AfSettingsSwitchOnStrokeBrush"] = palette["AfSettingsActionInkBrush"];
        palette["AfSettingsSwitchKnobOffBrush"] = PearlSolid("#7C7C7C");
        palette["AfSettingsSwitchKnobOnBrush"] = jetBlack;

        palette["AfSettingsSliderTrackBrush"] = PearlSolid("#262626");
        palette["AfPanelSliderFillBrush"] = palette["AfSettingsSliderFillBrush"] = crispWhite;
        palette["AfSettingsSliderThumbFillBrush"] = PearlSolid("#FFFFFF");
        palette["AfSettingsSliderThumbStrokeBrush"] = jetBlack;
        palette["AfSettingsFocusBrush"] = PearlSolid("#8A8A8A");
        palette["AfSettingsScrollThumbBrush"] = PearlSolid("#303030");
        palette["AfSettingsScrollThumbHoverBrush"] = PearlSolid("#4C4C4C");
    }

    internal static void ApplyPopup(ResourceDictionary palette, Color surface, Color accent, bool highContrast) =>
        ApplyPopup(palette, surface, accent, ResolveAppDarkMode(), highContrast);

    internal static void ApplyPopup(ResourceDictionary palette, Color surface, Color accent, bool dark, bool highContrast)
    {
        void Put(string name, Brush brush) => palette["AfSettings" + name + "Brush"] = brush;

        // A small hint of the cover belongs on the switches and icons, never on the reading surface.
        var pigment = OklchColor.FromColor(accent);
        Put("CapsuleMenuSurface", highContrast ? SystemColors.WindowBrush : PearlSolid(dark ? "#131313" : "#F8F8F8"));
        Put("CapsuleMenuTile", highContrast ? SystemColors.WindowBrush : PearlSolid(dark ? "#252525" : "#EAEAEA"));
        Put("ActionInk", highContrast ? SystemColors.WindowTextBrush :
            SolidOklch(dark ? 0.86 : 0.43, Math.Min(pigment.C, dark ? 0.065 : 0.095), pigment.H));
        Put("ActionKnob", highContrast ? SystemColors.WindowBrush : PearlSolid(dark ? "#131316" : "#FFFFFF"));
        Put("ActionTrack", highContrast ? SystemColors.WindowTextBrush : PearlSolid(dark ? "#515151" : "#CDCDCD"));
        Put("ActionThumb", highContrast ? SystemColors.WindowBrush : PearlSolid(dark ? "#D6D6D6" : "#636363"));
        if (highContrast)
        {
            Put("MenuSurface", SystemColors.WindowBrush);
            Put("PlayerMenuSurface", SystemColors.WindowBrush);
            Put("CompactSurface", SystemColors.WindowBrush);
            Put("DialogSurface", SystemColors.WindowBrush);
            Put("Popup", SystemColors.WindowBrush);
            Put("PopupRim", SystemColors.WindowTextBrush);
            Put("PopupOuterFrame", SystemColors.WindowTextBrush);
            Put("PopupText", SystemColors.WindowTextBrush);
            Put("PopupMutedText", SystemColors.WindowTextBrush);
            Put("PopupAccent", SystemColors.HighlightBrush);
            Put("PopupAccentHover", SystemColors.HighlightBrush);
            Put("PopupAccentPressed", SystemColors.HighlightBrush);
            Put("PopupOnAccent", SystemColors.HighlightTextBrush);
            Put("PopupHover", SystemColors.HighlightBrush);
            Put("PopupHoverText", SystemColors.HighlightTextBrush);
            Put("PopupSelected", SystemColors.HighlightBrush);
            Put("PopupSelectedHover", SystemColors.HighlightBrush);
            Put("PopupDivider", SystemColors.GrayTextBrush);
            Put("PopupSheen", Brushes.Transparent);
            Put("PopupControlFill", SystemColors.ControlBrush);
            Put("PopupControlHover", SystemColors.HighlightBrush);
            Put("TooltipSurface", SystemColors.WindowBrush);
            Put("TooltipBorder", SystemColors.WindowTextBrush);
            Put("TooltipText", SystemColors.WindowTextBrush);
            Put("ScrollThumb", SystemColors.WindowTextBrush);
            Put("ScrollThumbHover", SystemColors.HighlightBrush);
        }
        else if (dark)
        {
            var dye = OklchColor.FromColor(surface);
            var tint = CurateWorkspaceTint(dye, dark: true);
            // Keep selected and interactive gray surfaces ultra-clean near-neutral graphite (never muddy brown).
            double neutralC = tint.C * 0.48;
            var accentOklch = OklchColor.FromColor(accent);
            var onAccentColor = PearlTone(accentOklch, 0.155, 0.28);
            var safeAccent = EnsureContrastAgainst(accent, onAccentColor, minRatio: 6.2, lighten: true);
            var accentOk = OklchColor.FromColor(safeAccent);
            var sheetSurface = SolidOklch(0.220, tint.C * 0.92, tint.H);
            var menuSurface = SolidOklch(0.218, tint.C * 0.88, tint.H);
            var compactSurface = SolidOklch(0.222, tint.C * 0.90, tint.H);
            var dialogSurface = SolidOklch(0.232, tint.C * 0.92, tint.H);
            var text = SolidOklch(0.955, neutralC * 0.25, tint.H);
            var muted = SolidOklch(0.764, neutralC * 0.45, tint.H);

            Put("MenuSurface", sheetSurface);
            Put("PlayerMenuSurface", menuSurface);
            Put("CompactSurface", compactSurface);
            Put("DialogSurface", dialogSurface);
            Put("Popup", sheetSurface);
            // Dry, quiet uniform matte hairline — eliminates greasy top highlight glare and jagged double-border seams.
            Put("PopupRim", SolidOklch(0.95, neutralC * 0.18, tint.H, 18));
            Put("PopupOuterFrame", Brushes.Transparent);
            Put("PopupText", text);
            Put("PopupMutedText", muted);
            Put("PopupAccent", Frozen(new SolidColorBrush(safeAccent)));
            Put("PopupAccentHover", Frozen(new SolidColorBrush(new OklchColor(Math.Min(0.89, accentOk.L + 0.055), accentOk.C * 0.96, accentOk.H).ToColor())));
            Put("PopupAccentPressed", Frozen(new SolidColorBrush(new OklchColor(Math.Max(0.56, accentOk.L - 0.065), accentOk.C * 1.04, accentOk.H).ToColor())));
            Put("PopupOnAccent", Frozen(new SolidColorBrush(onAccentColor)));
            // Modern plush flat neutral-gray selected pill (#2B2C31 over #1B1C20) + velvety matte hover wash.
            Put("PopupHover", SolidOklch(0.96, neutralC * 0.18, tint.H, 22));
            Put("PopupHoverText", SolidOklch(0.985, neutralC * 0.10, tint.H));
            Put("PopupSelected", SolidOklch(0.296, neutralC * 0.80, tint.H));
            Put("PopupSelectedHover", SolidOklch(0.328, neutralC * 0.80, tint.H));
            Put("PopupDivider", SolidOklch(0.94, neutralC * 0.20, tint.H, 16));
            // Keep decorative top sheen transparent so dark popups stay dry velvety matte, never oily.
            Put("PopupSheen", Brushes.Transparent);
            Put("PopupControlFill", SolidOklch(0.278, neutralC * 0.90, tint.H));
            Put("PopupControlHover", SolidOklch(0.314, neutralC * 0.90, tint.H));
            // Pure dry velvety matte studio-graphite tooltip (zero vertical gloss, zero warm-brown mud).
            double tooltipC = Math.Min(0.005, tint.C * 0.65);
            Put("TooltipSurface", SolidOklch(0.264, tooltipC, tint.H));
            Put("TooltipBorder", SolidOklch(0.95, neutralC * 0.15, tint.H, 20));
            Put("TooltipText", SolidOklch(0.965, neutralC * 0.10, tint.H));
            Put("ScrollThumb", SolidOklch(0.92, neutralC * 0.20, tint.H, 48));
            Put("ScrollThumbHover", SolidOklch(0.96, neutralC * 0.20, tint.H, 86));
        }
        else
        {
            var dye = OklchColor.FromColor(surface);
            var tint = CurateWorkspaceTint(dye, dark: false);
            double neutralC = tint.C * 0.50;
            var sheetSurface = SolidOklch(0.986, tint.C * 0.45, tint.H);
            var menuSurface = SolidOklch(0.988, tint.C * 0.40, tint.H);
            var compactSurface = SolidOklch(0.990, tint.C * 0.40, tint.H);
            var dialogSurface = SolidOklch(0.995, tint.C * 0.30, tint.H);
            var text = SolidOklch(0.205, tint.C * 0.60, tint.H);
            var muted = SolidOklch(0.425, tint.C * 0.72, tint.H);
            var onAccentColor = PearlColor("#FAFCFD");
            var safeAccent = EnsureContrastAgainst(accent, onAccentColor, minRatio: 5.2, lighten: false);
            var accentOk = OklchColor.FromColor(safeAccent);

            Put("MenuSurface", sheetSurface);
            Put("PlayerMenuSurface", menuSurface);
            Put("CompactSurface", compactSurface);
            Put("DialogSurface", dialogSurface);
            Put("Popup", sheetSurface);
            Put("PopupRim", SolidOklch(0.20, neutralC * 0.45, tint.H, 24));
            Put("PopupOuterFrame", Brushes.Transparent);
            Put("PopupText", text);
            Put("PopupMutedText", muted);
            Put("PopupAccent", Frozen(new SolidColorBrush(safeAccent)));
            Put("PopupAccentHover", Frozen(new SolidColorBrush(new OklchColor(Math.Max(0.28, accentOk.L - 0.045), accentOk.C * 1.04, accentOk.H).ToColor())));
            Put("PopupAccentPressed", Frozen(new SolidColorBrush(new OklchColor(Math.Max(0.24, accentOk.L - 0.085), accentOk.C * 1.06, accentOk.H).ToColor())));
            Put("PopupOnAccent", Frozen(new SolidColorBrush(onAccentColor)));
            Put("PopupHover", SolidOklch(0.20, neutralC * 0.45, tint.H, 14));
            Put("PopupHoverText", SolidOklch(0.160, neutralC * 0.50, tint.H));
            Put("PopupSelected", SolidOklch(0.926, neutralC * 0.55, tint.H));
            Put("PopupSelectedHover", SolidOklch(0.900, neutralC * 0.58, tint.H));
            Put("PopupDivider", SolidOklch(0.20, neutralC * 0.45, tint.H, 16));
            Put("PopupSheen", Brushes.Transparent);
            Put("PopupControlFill", SolidOklch(0.998, tint.C * 0.18, tint.H));
            Put("PopupControlHover", SolidOklch(0.956, neutralC * 0.60, tint.H));
            Put("TooltipSurface", SolidOklch(0.992, tint.C * 0.25, tint.H));
            Put("TooltipBorder", SolidOklch(0.20, neutralC * 0.45, tint.H, 24));
            Put("TooltipText", SolidOklch(0.180, neutralC * 0.50, tint.H));
            Put("ScrollThumb", SolidOklch(0.22, neutralC * 0.45, tint.H, 48));
            Put("ScrollThumbHover", SolidOklch(0.22, neutralC * 0.45, tint.H, 86));
        }

        // These keys are read directly by WPF-UI's menu templates and PopupAppearancePolicy.
        palette["AppMenuBackgroundBrush"] = palette["ContextMenuBackground"] = palette["AfSettingsPlayerMenuSurfaceBrush"];
        palette["MenuBarItemBackgroundPressed"] = palette["MenuBarItemBackgroundSelected"] = palette["AfSettingsPopupHoverBrush"];
        palette["MenuBarItemTextForegroundPressed"] = palette["AfSettingsPopupHoverTextBrush"];
        palette["MenuBarItemBorderBrush"] = palette["AfSettingsPopupDividerBrush"];
    }

    internal static void ApplyPopupControls(ResourceDictionary palette, bool highContrast)
    {
        var accent = palette["AfSettingsPopupAccentBrush"] is SolidColorBrush sb ? sb.Color : Colors.Silver;
        ApplyPopupControls(palette, accent, accent, ResolveAppDarkMode(), highContrast);
    }

    // Apply after the base controls and shared popup brushes have populated the dictionary.
    internal static void ApplyPopupControls(ResourceDictionary palette, Color surface, Color accent, bool dark, bool highContrast)
    {
        if (highContrast) return;

        var dye = OklchColor.FromColor(surface);
        var tint = CurateWorkspaceTint(dye, dark);
        var accentBrush = (SolidColorBrush)palette["AfSettingsPopupAccentBrush"];
        var ink = OklchColor.FromColor(accentBrush.Color);

        palette["AfSettingsPrimaryTextBrush"] = palette["AfSettingsPopupTextBrush"];
        palette["AfSettingsMutedTextBrush"] = palette["AfSettingsPopupMutedTextBrush"];
        palette["AfSettingsDividerBrush"] = palette["AfSettingsPopupDividerBrush"];
        palette["AfSettingsSwitchFillBrush"] = accentBrush;
        palette["AfSettingsSliderFillBrush"] = accentBrush;
        palette["AfSettingsAccentIndicatorBrush"] = accentBrush;

        if (dark)
        {
            double neutralC = tint.C * 0.45;
            palette["AfSettingsSubtleTextBrush"] = SolidOklch(0.648, neutralC * 0.45, tint.H);
            palette["AfSettingsSelectedTextBrush"] = SolidOklch(0.988, neutralC * 0.12, tint.H);
            palette["AfSettingsWellBrush"] = SolidOklch(0.164, tint.C * 0.85, tint.H);
            palette["AfSettingsSearchFillBrush"] = SolidOklch(0.206, neutralC * 0.90, tint.H);
            palette["AfSettingsHoverBrush"] = SolidOklch(0.96, neutralC * 0.20, tint.H, 18);
            // Pure dry velvety matte neutral-gray selection states (zero glossy top bevel).
            palette["AfSettingsSelectionBrush"] = SolidOklch(0.302, neutralC * 0.80, tint.H);
            palette["AfSettingsSelectionHoverBrush"] = SolidOklch(0.332, neutralC * 0.80, tint.H);
            palette["AfSettingsSelectionStrokeBrush"] = SolidOklch(0.95, neutralC * 0.15, tint.H, 14);
            palette["AfSettingsSelectionSheenBrush"] = Brushes.Transparent;
            palette["AfSettingsNavActiveFillBrush"] = SolidOklch(0.278, neutralC * 0.80, tint.H);
            palette["AfSettingsNavActiveHoverFillBrush"] = SolidOklch(0.306, neutralC * 0.80, tint.H);
            palette["AfSettingsNavActiveStrokeBrush"] = Brushes.Transparent;
            palette["AfSettingsButtonFillBrush"] = palette["AfSettingsPopupControlFillBrush"];
            palette["AfSettingsButtonHoverBrush"] = palette["AfSettingsPopupControlHoverBrush"];
            palette["AfSettingsControlFillBrush"] = palette["AfSettingsPopupControlFillBrush"];
            palette["AfSettingsControlHoverBrush"] = palette["AfSettingsPopupControlHoverBrush"];
            palette["AfSettingsControlPressedBrush"] = SolidOklch(0.214, neutralC * 0.88, tint.H);
            palette["AfSettingsButtonStrokeBrush"] = SolidOklch(0.95, neutralC * 0.15, tint.H, 18);
            palette["AfSettingsButtonHoverStrokeBrush"] = SolidOklch(0.96, neutralC * 0.15, tint.H, 32);
            palette["AfSettingsFocusBrush"] = SolidOklch(0.96, neutralC * 0.25, tint.H, 88);
            palette["AfSettingsSwitchOffFillBrush"] = SolidOklch(0.242, neutralC * 0.80, tint.H);
            palette["AfSettingsSwitchOutlineBrush"] = SolidOklch(0.92, neutralC * 0.20, tint.H, 34);
            palette["AfSettingsSwitchOnStrokeBrush"] = SolidInk(ink, 0.88, 0.35, 86);
            palette["AfSettingsSwitchKnobOnBrush"] = SolidInk(ink, 0.16, 0.22);
            palette["AfSettingsSwitchKnobOffBrush"] = SolidOklch(0.89, neutralC * 0.10, tint.H);
            palette["AfSettingsSliderTrackBrush"] = SolidOklch(0.92, neutralC * 0.20, tint.H, 36);
            palette["AfSettingsSliderThumbFillBrush"] = SolidOklch(0.98, neutralC * 0.06, tint.H);
            palette["AfSettingsSliderThumbStrokeBrush"] = SolidOklch(0.12, neutralC * 0.15, tint.H, 78);
            palette["AfSettingsBadgeNeutralBgBrush"] = SolidOklch(0.95, neutralC * 0.25, tint.H, 22);
            palette["AfSettingsCaptionHoverBrush"] = SolidOklch(0.95, neutralC * 0.25, tint.H, 26);
            palette["AfSettingsCaptionPressedBrush"] = SolidOklch(0.95, neutralC * 0.25, tint.H, 40);
            palette["AfSettingsScrollThumbColor"] = OklchWithAlpha(0.92, neutralC * 0.20, tint.H, 46);
            palette["AfSettingsTrackHoverColor"] = OklchWithAlpha(0.96, neutralC * 0.20, tint.H, 82);
        }
        else
        {
            double neutralC = tint.C * 0.50;
            palette["AfSettingsSubtleTextBrush"] = SolidOklch(0.515, tint.C * 0.70, tint.H);
            palette["AfSettingsSelectedTextBrush"] = SolidOklch(0.160, neutralC * 0.55, tint.H);
            palette["AfSettingsWellBrush"] = SolidOklch(0.924, tint.C * 0.80, tint.H);
            palette["AfSettingsSearchFillBrush"] = SolidOklch(0.994, tint.C * 0.25, tint.H);
            palette["AfSettingsHoverBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 12);
            palette["AfSettingsSelectionBrush"] = SolidOklch(0.998, neutralC * 0.12, tint.H);
            palette["AfSettingsSelectionHoverBrush"] = SolidOklch(1.0, 0, tint.H);
            palette["AfSettingsSelectionStrokeBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 22);
            palette["AfSettingsSelectionSheenBrush"] = Brushes.Transparent;
            palette["AfSettingsNavActiveFillBrush"] = SolidOklch(0.918, neutralC * 0.55, tint.H);
            palette["AfSettingsNavActiveHoverFillBrush"] = SolidOklch(0.896, neutralC * 0.58, tint.H);
            palette["AfSettingsNavActiveStrokeBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 16);
            palette["AfSettingsButtonFillBrush"] = palette["AfSettingsPopupControlFillBrush"];
            palette["AfSettingsButtonHoverBrush"] = palette["AfSettingsPopupControlHoverBrush"];
            palette["AfSettingsControlFillBrush"] = palette["AfSettingsPopupControlFillBrush"];
            palette["AfSettingsControlHoverBrush"] = palette["AfSettingsPopupControlHoverBrush"];
            palette["AfSettingsControlPressedBrush"] = SolidOklch(0.926, neutralC * 0.65, tint.H);
            palette["AfSettingsButtonStrokeBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 24);
            palette["AfSettingsButtonHoverStrokeBrush"] = SolidOklch(0.20, neutralC * 0.55, tint.H, 40);
            palette["AfSettingsFocusBrush"] = SolidOklch(0.24, neutralC * 0.50, tint.H, 82);
            palette["AfSettingsSwitchOffFillBrush"] = SolidOklch(0.848, neutralC * 0.65, tint.H);
            palette["AfSettingsSwitchOutlineBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 26);
            palette["AfSettingsSwitchOnStrokeBrush"] = SolidInk(ink, 0.34, 0.45, 92);
            palette["AfSettingsSwitchKnobOnBrush"] = SolidOklch(0.996, 0, tint.H);
            palette["AfSettingsSwitchKnobOffBrush"] = SolidOklch(0.996, 0, tint.H);
            palette["AfSettingsSliderTrackBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 34);
            palette["AfSettingsSliderThumbFillBrush"] = SolidOklch(0.998, 0, tint.H);
            palette["AfSettingsSliderThumbStrokeBrush"] = SolidOklch(0.24, neutralC * 0.45, tint.H, 54);
            palette["AfSettingsBadgeNeutralBgBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 13);
            palette["AfSettingsCaptionHoverBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 16);
            palette["AfSettingsCaptionPressedBrush"] = SolidOklch(0.20, neutralC * 0.45, tint.H, 28);
            palette["AfSettingsScrollThumbColor"] = OklchWithAlpha(0.22, neutralC * 0.45, tint.H, 46);
            palette["AfSettingsTrackHoverColor"] = OklchWithAlpha(0.22, neutralC * 0.45, tint.H, 84);
        }
    }

    internal static void ApplyCardPopups(ResourceDictionary palette, ImageSource? artwork, bool highContrast)
    {
        var theme = ResolveSurfaceTheme(artwork, followCardPolarity: true);
        Apply(palette, theme.IsDark, theme.Accent, highContrast);
        ApplyPopup(palette, theme.Surface, theme.Accent, theme.IsDark, highContrast);
        ApplyPopupControls(palette, theme.Surface, theme.Accent, theme.IsDark, highContrast);
    }

    private static Color EnsureContrastAgainst(Color foreground, Color background, double minRatio, bool lighten)
    {
        if (PanelArtworkPalettePolicy.ContrastRatio(foreground, background) >= minRatio)
            return foreground;

        var ok = OklchColor.FromColor(foreground);
        for (int step = 0; step < 24; step++)
        {
            double nextL = lighten ? Math.Min(0.94, ok.L + 0.02) : Math.Max(0.18, ok.L - 0.02);
            ok = ok with { L = nextL, C = Math.Min(ok.C, OklchColor.MaxSrgbChroma(nextL, ok.H) * 0.95) };
            var candidate = ok.ToColor();
            if (PanelArtworkPalettePolicy.ContrastRatio(candidate, background) >= minRatio)
                return candidate;
        }
        return ok.ToColor();
    }

    private static Color PearlTone(OklchColor dye, double lightness, double strength, byte opacity = 255)
    {
        var tone = new OklchColor(lightness, dye.C * strength, dye.H).ToColor();
        tone.A = opacity;
        return tone;
    }

    private static Brush SolidInk(OklchColor dye, double lightness, double strength, byte opacity = 255) =>
        Frozen(new SolidColorBrush(PearlTone(dye, lightness, strength, opacity)));

    private static Brush CreateLightCapsulePreviewSurface(OklchColor dye) => Layer(
        PearlLine(new(0, 0.2), new(1, 0.8),
            new(PearlTone(dye, Math.Min(0.91, dye.L + 0.015), 0.76, 246), 0),
            new(PearlTone(dye, 0.96, 0.24, 244), 0.70),
            new(PearlTone(dye, 0.98, 0.10, 246), 1)),
        Wash(new Point(0.88, -0.15), 0.72, 0.76,
            PearlStop(0, "#68FFFFFF"), PearlStop(1, "#00FFFFFF")));

    private static Brush CreateDarkCapsulePreviewSurface(OklchColor dye) => Layer(
        PearlLine(new(0, 0.2), new(1, 0.8),
            new(PearlTone(dye, Math.Max(0.25, dye.L + 0.01), 0.92, 246), 0),
            new(PearlTone(dye, 0.195, 0.56, 244), 0.66),
            new(PearlTone(dye, 0.165, 0.36, 246), 1)),
        Wash(new Point(0.14, 0.10), 0.72, 0.90,
            new(PearlTone(dye, 0.50, 0.86, 56), 0),
            new(PearlTone(dye, 0.50, 0.86, 0), 1)));

    private static double SampleHueCurve(double hue, double[] values)
    {
        double h = ((hue % 360.0) + 360.0) % 360.0;
        int count = GlassHueAnchors.Length;
        for (int i = 0; i < count; i++)
        {
            double a0 = GlassHueAnchors[i];
            int next = (i + 1) % count;
            double a1 = GlassHueAnchors[next];
            double span = next == 0 ? (360.0 - a0 + a1) : (a1 - a0);
            double dist = (h - a0 + 360.0) % 360.0;
            if (dist <= span)
            {
                double t = span > 1e-6 ? dist / span : 0.0;
                return values[i] + (values[next] - values[i]) * t;
            }
        }
        return values[0];
    }

    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0, 1);

    private static Color PearlColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static Brush PearlSolid(string hex) => Frozen(new SolidColorBrush(PearlColor(hex)));

    private static GradientStop PearlStop(double offset, string hex) => new(PearlColor(hex), offset);

    private static LinearGradientBrush PearlLine(Point start, Point end, params GradientStop[] stops) =>
        Frozen(new LinearGradientBrush(new GradientStopCollection(stops), start, end));
}
