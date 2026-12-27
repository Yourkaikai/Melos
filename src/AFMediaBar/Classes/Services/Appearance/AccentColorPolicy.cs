using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 应用统一的强调色调色板：一个原始强调色加上由它派生的悬停、按下、淡色与"强调色上的文字色"。
/// The application's unified accent palette: the raw accent plus derived hover, pressed, tint, and on-accent text colors.
/// </summary>
public readonly record struct AccentPalette(Color Accent, Color Hover, Color Pressed, Color Tint, Color OnAccent);

/// <summary>
/// 从系统强调色派生整套调色板，不执行资源写入或窗口重应用。
/// Derives the whole accent palette from the system accent color without touching resources or windows.
/// </summary>
public static class AccentColorPolicy
{
    /// <summary>淡色底的透明度（约 12%），用于选中卡片、芯片与图示底片。/ Alpha of the tinted surface (about 12%) used by selected cards, chips, and diagram plates.</summary>
    private const byte TintAlpha = 31;

    /// <summary>悬停与按下档相对原始强调色的混合比例。/ Mix ratio of the hover and pressed shades against the raw accent.</summary>
    private const double HoverMix = 0.12;
    private const double PressedMix = 0.16;

    /// <summary>
    /// 外观页上直接可点的强调色预设。取值覆盖色轮的主要区段而不是 Windows 个性化里的那一组，
    /// 因为系统调色板的颜色会随系统版本与主题变化，写死它反而会让"预设"与用户看到的不一致。
    /// Accent presets offered as swatches on the appearance page. They cover the main sectors of the colour wheel rather than the
    /// set Windows personalisation shows, because the system palette varies with the Windows build and theme, which would make
    /// written-down presets disagree with what the user sees there.
    /// </summary>
    public static IReadOnlyList<Color> Presets { get; } =
    [
        Color.FromRgb(0x00, 0x78, 0xD4),
        Color.FromRgb(0x00, 0x99, 0xBC),
        Color.FromRgb(0x10, 0x7C, 0x10),
        Color.FromRgb(0x87, 0x64, 0x00),
        Color.FromRgb(0xC4, 0x2B, 0x1C),
        Color.FromRgb(0xE3, 0x00, 0x8C),
        Color.FromRgb(0x88, 0x17, 0x98),
        Color.FromRgb(0x7C, 0x3A, 0xED),
        Color.FromRgb(0x4A, 0x54, 0x5E),
        Color.FromRgb(0x76, 0x76, 0x76)
    ];

    /// <summary>
    /// 解析本次要用的原始强调色：选"自定义"且文本可解析时用用户色，其余情况一律跟随系统。
    /// 无法解析自选色时 MUST 回退系统色而不是让调色板变成空值——那会把每一个强调色画刷变成透明。
    /// Resolves the raw accent for this pass: the user's colour when "custom" is selected and its text parses, the system accent
    /// otherwise. An unparsable custom colour MUST fall back to the system one instead of feeding an empty value into the palette,
    /// which would turn every accent brush transparent.
    /// </summary>
    /// <param name="systemAccent">系统原始强调色。/ Raw system accent.</param>
    /// <param name="mode">设置里的强调色来源。/ Accent source from the settings.</param>
    /// <param name="customHex">设置里保存的自选色文本。/ Custom colour text stored in the settings.</param>
    /// <param name="artworkAccent">从当前封面提取出的强调色。/ Accent color extracted from the current artwork.</param>
    public static Color ResolveRequested(Color systemAccent, AccentColorMode mode, string? customHex, Color? artworkAccent = null)
    {
        if (mode == AccentColorMode.FollowArtwork && artworkAccent.HasValue)
            return artworkAccent.Value;

        if (mode == AccentColorMode.Custom && ColorHex.TryParse(customHex, out var custom))
            return custom;

        return systemAccent;
    }

    /// <summary>
    /// 由系统强调色、主题明暗与高对比度状态生成调色板。
    /// Builds the palette from the system accent color, theme brightness, and high-contrast state.
    /// </summary>
    /// <param name="systemAccent">系统原始强调色（可带 alpha，函数只取其 RGB）。/ Raw system accent; only its RGB channels are used.</param>
    /// <param name="darkTheme">当前是否为深色主题，决定悬停/按下往哪个方向混合。/ Whether the theme is dark, which decides the direction of the hover and pressed mixes.</param>
    /// <param name="highContrast">是否处于高对比度；此时整套颜色改用系统高亮色。/ Whether high contrast is active, in which case the system highlight colors are used.</param>
    public static AccentPalette Build(Color systemAccent, bool darkTheme, bool highContrast)
    {
        if (highContrast)
        {
            // 高对比度下强调色必须交出控制权：轨道、填充与文字色都取系统高亮色，避免与系统调色板冲突。
            // High contrast takes precedence: track, fill, and text colors come from the system highlight colors so the
            // application cannot fight the system palette.
            var highlight = Opaque(SystemColors.HighlightColor);
            var highlightText = Opaque(SystemColors.HighlightTextColor);
            return new AccentPalette(highlight, highlight, highlight, WithAlpha(highlight, TintAlpha), highlightText);
        }

        var accent = ReadableAccent(Opaque(systemAccent), darkTheme);
        var ink = ResolveOnAccent(accent);
        Color State(Color toward, double ratio)
        {
            var value = Mix(accent, toward, ratio);
            if (PanelArtworkPalettePolicy.ContrastRatio(value, ink) >= 4.5) return value;
            // Keep the same foreground while approaching the contrast boundary.
            for (int i = 99; i > 0; i--)
            {
                value = Mix(accent, toward, ratio * i / 100);
                if (PanelArtworkPalettePolicy.ContrastRatio(value, ink) >= 4.5) return value;
            }
            return accent;
        }
        return new AccentPalette(
            accent,
            State(darkTheme ? Colors.White : Colors.Black, HoverMix),
            State(darkTheme ? Colors.Black : Colors.White, PressedMix),
            WithAlpha(accent, TintAlpha), ink);
    }

    /// <summary>
    /// 在强调色底上选择可读的文字色：按相对亮度在近黑与纯白之间取对比度更高的一侧。
    /// Picks a readable text color on an accent fill: the higher-contrast side between near-black and white.
    /// </summary>
    public static Color ResolveOnAccent(Color accent)
    {
        var luminance = RelativeLuminance(accent);
        var contrastWithWhite = 1.05 / (luminance + 0.05);
        var dark = Color.FromRgb(0x1C, 0x1C, 0x1C);
        var contrastWithDark = (luminance + 0.05) / (RelativeLuminance(dark) + 0.05);
        if (contrastWithWhite < 4.5 && contrastWithDark < 4.5) return Colors.Black;
        return contrastWithWhite >= contrastWithDark ? Colors.White : dark;
    }

    internal static Color ReadableAccent(Color color, bool darkTheme) =>
        Against(color, darkTheme ? Color.FromRgb(32, 32, 32) : Color.FromRgb(243, 243, 243));

    internal static Color Against(Color ink, Color background, double minimum = 3)
    {
        var raw = Opaque(ink);
        bool Readable(Color sample) => PanelArtworkPalettePolicy.ContrastRatio(
            Mix(background, sample, sample.A / 255d), background) >= minimum;
        if (Readable(ink)) return ink;
        var pole = PanelArtworkPalettePolicy.ContrastRatio(Colors.White, background) >
            PanelArtworkPalettePolicy.ContrastRatio(Colors.Black, background) ? Colors.White : Colors.Black;
        int lo = 0, hi = 255;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            var candidate = Mix(raw, pole, mid / 255d);
            if (Readable(candidate)) hi = mid;
            else lo = mid + 1;
        }
        return Mix(raw, pole, hi / 255d);
    }

    private static Color Opaque(Color color) => Color.FromRgb(color.R, color.G, color.B);

    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    private static Color Mix(Color left, Color right, double ratio)
    {
        ratio = Math.Clamp(ratio, 0, 1);
        return Color.FromRgb(
            (byte)Math.Round(left.R + (right.R - left.R) * ratio),
            (byte)Math.Round(left.G + (right.G - left.G) * ratio),
            (byte)Math.Round(left.B + (right.B - left.B) * ratio));
    }

    private static double RelativeLuminance(Color color) =>
        0.2126 * OklchColor.SrgbByteToLinear(color.R) +
        0.7152 * OklchColor.SrgbByteToLinear(color.G) +
        0.0722 * OklchColor.SrgbByteToLinear(color.B);
}
