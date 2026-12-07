using System.Buffers;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 根据封面解析完整播放器的表面、光照和前景色。浅色封面保留纸面色调，大块色彩可为深色背景染色。
/// Resolves the expanded player's surface, lighting and foregrounds from the artwork.
/// Pale sleeves with little color retain their paper tone. Larger areas of color can dye a dark stage.
/// </summary>
public static partial class PanelColorFieldPolicy
{
    private const int SampleSide = 36;

    /// <summary>完整播放器表面、环境光、歌词与控制区共用的配色。 / Colors shared by the expanded player's surface, ambient lights, lyrics, and controls.</summary>
    public readonly record struct ColorFieldPalette(
        bool IsLightSurface,
        Color FieldStart,
        Color FieldMid,
        Color FieldEnd,
        Color SeamColor,
        Color Orb1Core,
        Color Orb2Core,
        Color Orb3Core,
        Color OuterAura,
        Color CardBorder,
        Color CardTopSheen,
        Color LyricSung,
        Color LyricPeak,
        Color LyricUnsung,
        Color LyricContext,
        Color LyricHalo,
        Color DockBackground,
        Color DockBorder,
        Color DockInk,
        Color DockInkStrong,
        Color DockHover,
        Color OrbButtonStart,
        Color OrbButtonEnd,
        Color OrbButtonBorder,
        Color OrbButtonInk,
        Color ProgressTrack,
        Color ProgressTail,
        Color ProgressTip,
        Color ProgressGlow,
        Color HeartActive)
    {
        /// <summary>次要色彩在封面中的归一化质心位置。 / Normalized focal position of the secondary pigment within the cover.</summary>
        public Point? AccentCenter { get; init; }
        /// <summary>反射/暗部色彩在封面中的归一化质心位置。 / Normalized focal position of the reflected or shadow pigment within the cover.</summary>
        public Point? ReflectionCenter { get; init; }
        /// <summary>从封面提取的真实次要高亮色，用于多色素冷暖光晕层次。 / Genuine secondary artwork highlight color for nuanced multi-pigment atmospheric lighting.</summary>
        public Color? AccentHighlight { get; init; }
        /// <summary>从封面提取的深部暗影底色，用于暗部景深与冷暖反差。 / Genuine deep shadow undertone extracted from the artwork for atmospheric depth.</summary>
        public Color? ShadowUndertone { get; init; }
    }

    public static ColorFieldPalette Resolve(ImageSource? artwork, Color fallbackAccent, Color? secondaryHint = null, bool followArtwork = true,
        bool useAlbumLights = true)
    {
        if (!followArtwork)
            return BuildFromColor(fallbackAccent, secondaryHint, isLightCover: false, isChromatic: true);

        if (TryAnalyzeCover(artwork, useAlbumLights, out var sample))
        {
            if (useAlbumLights)
            {
                if (sample.PaperTint is { } paper)
                    return ProjectPaperArtwork(paper, sample.Secondary);

                return ProjectAlbumStage(sample.Pigments!, sample.Dominant, sample.RightEdge);
            }

            return BuildFromColor(sample.Dominant, sample.Secondary ?? secondaryHint,
                sample.IsLightGalleryCover, sample.IsChromatic, sample.Tertiary, sample.DominanceRatio);
        }

        if (artwork is null && useAlbumLights)
            return ProjectStandbyStage();

        return BuildFromColor(fallbackAccent, secondaryHint, isLightCover: false, isChromatic: artwork is not null);
    }

    /// <summary>
    /// 缺封面或待机无媒体时使用的统一深黑曜石画廊色域：与左侧哑光黑胶封套保持同源明度与冷暖底色，
    /// 彻底消除左黑右灰的割裂断层，并保留克制的月银主光与极微弱暖香槟折射底韵。
    /// Unified deep obsidian gallery stage for missing-artwork and disconnected standby states:
    /// matches the matte vinyl placeholder sleeve in tonal depth, avoiding the abrupt black-vs-gray split
    /// while carrying soft moonlit-slate washes and a whisper-warm champagne undertone.
    /// </summary>
    internal static ColorFieldPalette ProjectStandbyStage()
    {
        var fieldStart = Color.FromRgb(0x10, 0x13, 0x19);
        var fieldMid = Color.FromRgb(0x17, 0x1B, 0x24);
        var fieldEnd = Color.FromRgb(0x11, 0x14, 0x1C);
        var orb1 = Color.FromRgb(0x26, 0x2D, 0x3B);
        var orb2 = Color.FromRgb(0x1F, 0x26, 0x35);
        var orb3 = Color.FromRgb(0x26, 0x21, 0x22);

        return new ColorFieldPalette(
            IsLightSurface: false,
            FieldStart: fieldStart,
            FieldMid: fieldMid,
            FieldEnd: fieldEnd,
            SeamColor: Color.FromRgb(0x14, 0x18, 0x20),
            Orb1Core: orb1,
            Orb2Core: orb2,
            Orb3Core: orb3,
            OuterAura: Color.FromArgb(0x3E, 0x32, 0x3E, 0x52),
            CardBorder: Color.FromArgb(0x2A, 0xE0, 0xE8, 0xF5),
            CardTopSheen: Color.FromArgb(0x32, 0xDC, 0xE6, 0xF8),
            LyricSung: Colors.White,
            LyricPeak: Color.FromRgb(0xFF, 0xF4, 0xDE),
            LyricUnsung: Color.FromArgb(0x9A, 0xE2, 0xE8, 0xF2),
            LyricContext: Color.FromArgb(0xE8, 0xDD, 0xE4, 0xF0),
            LyricHalo: Color.FromArgb(0x4A, 0xE6, 0xCA, 0x96),
            DockBackground: Color.FromArgb(0x00, fieldEnd.R, fieldEnd.G, fieldEnd.B),
            DockBorder: Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
            DockInk: Color.FromArgb(0xD8, 0xE4, 0xEC, 0xF8),
            DockInkStrong: Colors.White,
            DockHover: Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF),
            OrbButtonStart: Color.FromArgb(0x28, 0xF2, 0xF6, 0xFC),
            OrbButtonEnd: Color.FromArgb(0x12, 0xE2, 0xEA, 0xF6),
            OrbButtonBorder: Color.FromArgb(0x42, 0xFF, 0xFF, 0xFF),
            OrbButtonInk: Colors.White,
            ProgressTrack: Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF),
            ProgressTail: Color.FromArgb(0xCC, 0xB6, 0xC2, 0xD4),
            ProgressTip: Color.FromRgb(0xF5, 0xF7, 0xFA),
            ProgressGlow: Color.FromArgb(0x7A, 0xD0, 0xDD, 0xF0),
            HeartActive: Color.FromRgb(0xF5, 0x67, 0x76));
    }

    // Per-hue chroma ratios (dark gallery vs luminous daylight) and WCAG-calibrated daylight
    // FieldMid lightness ceilings across the 360-degree OKLCH wheel so bright azure/cerulean/coral/emerald
    // covers open into airy clarity matching their sleeve while yellow/chartreuse stay burnished without glare.
    private static readonly double[] StageHueAnchors = [15, 48, 82, 118, 152, 195, 238, 268, 305, 345];
    private static readonly double[] StageChromaRatios = [0.38, 0.32, 0.27, 0.24, 0.31, 0.32, 0.34, 0.33, 0.34, 0.37];
    private static readonly double[] StageLuminousChromaRatios = [0.29, 0.26, 0.24, 0.22, 0.26, 0.26, 0.30, 0.28, 0.28, 0.29];
    private static readonly double[] StageLuminousMidCeilings = [0.430, 0.412, 0.396, 0.384, 0.422, 0.436, 0.456, 0.448, 0.436, 0.432];

    private static double SampleHueTable(double hue, double[] values)
    {
        double h = ((hue % 360.0) + 360.0) % 360.0;
        int count = StageHueAnchors.Length;
        for (int i = 0; i < count; i++)
        {
            double a0 = StageHueAnchors[i];
            int next = (i + 1) % count;
            double a1 = StageHueAnchors[next];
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

    private static double SampleStageChromaRatio(double hue, double stageLift = 0.0)
    {
        double dark = SampleHueTable(hue, StageChromaRatios);
        double bright = SampleHueTable(hue, StageLuminousChromaRatios);
        return dark + (bright - dark) * Math.Clamp(stageLift, 0.0, 1.0);
    }

    private static double SampleLuminousMidCeiling(double hue) =>
        SampleHueTable(hue, StageLuminousMidCeilings);

    private static double RefineDarkStageHue(double hue, double stageLift = 0.0)
    {
        double h = ((hue % 360.0) + 360.0) % 360.0;
        double darkWeight = 1.0 - 0.55 * Math.Clamp(stageLift, 0.0, 1.0);
        // Keep dark khaki-yellow and olive (72°-128°) out of murky mud by nudging gently toward
        // burnished antique amber (< 106°) or clean twilight forest moss (>= 106°), while relaxing
        // the nudge on bright daylight covers so sunlit golds retain full hue fidelity.
        if (h >= 72.0 && h < 106.0)
        {
            double phase = (h - 72.0) / 34.0;
            double window = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * phase);
            return (h - 4.0 * window * darkWeight + 360.0) % 360.0;
        }
        if (h >= 106.0 && h <= 128.0)
        {
            double phase = (h - 106.0) / 22.0;
            double window = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * phase);
            return (h + 4.2 * window * darkWeight) % 360.0;
        }
        return h;
    }

    private static ColorFieldPalette ProjectPaperArtwork(Color tint, Color? accentHint = null)
    {
        var tone = OklchColor.FromColor(tint);
        // Preserve airy pastel stock tint (e.g. pale sky blue, blush rose, soft mint) without turning chalky.
        double chroma = tone.C >= 0.032
            ? Math.Clamp(tone.C * 0.82, 0.026, 0.058)
            : Math.Min(0.044, tone.C * 1.55);
        Color Shade(double lightness, double tintStrength = 1) =>
            new OklchColor(lightness, chroma * tintStrength, tone.H).ToColor();

        var ink = new OklchColor(0.18, Math.Min(0.055, chroma * 0.85), tone.H).ToColor();
        var orb2 = Shade(0.79, 0.72);
        var peakInk = new OklchColor(0.26, Math.Min(0.085, chroma * 1.15), tone.H).ToColor();
        Color? validAccent = null;
        if (accentHint is { A: >= 128 } accentColor)
        {
            var accentOk = OklchColor.FromColor(accentColor);
            if (accentOk.C >= 0.032)
            {
                validAccent = accentColor;
                // Whisper-soft watercolor wash and refined accent crest pulled from the cover's genuine focal detail.
                orb2 = new OklchColor(0.80, Math.Min(0.054, accentOk.C * 0.50), accentOk.H).ToColor();
                peakInk = new OklchColor(0.27, Math.Min(0.090, accentOk.C * 0.75), accentOk.H).ToColor();
            }
        }

        var orb3Paper = chroma >= 0.012
            ? new OklchColor(0.752, chroma * 1.06, (tone.H + 7.0) % 360.0).ToColor()
            : Shade(0.752, 1.06);

        var palette = BuildFromColor(tint, validAccent, isLightCover: true, isChromatic: false);
        return palette with
        {
            FieldStart = Shade(0.905, 0.68),
            FieldMid = Shade(0.822, 0.94),
            FieldEnd = Shade(0.794, 1.00),
            SeamColor = Shade(0.885, 0.74),
            Orb1Core = Shade(0.982, 0.14),
            Orb2Core = orb2,
            Orb3Core = orb3Paper,
            OuterAura = Alpha(Shade(0.84, 0.88), 0x44),
            LyricSung = ink,
            LyricPeak = peakInk,
            LyricUnsung = Alpha(ink, 0xC4),
            LyricContext = Alpha(ink, 0xF2),
            DockInk = Alpha(ink, 0xE2),
            DockInkStrong = ink,
            OrbButtonInk = ink
        };
    }

    private static ColorFieldPalette ProjectAlbumStage(IReadOnlyList<Pigment> pigments, Color neutral, Color rightEdge)
    {
        var main = pigments.Count > 0 ? pigments[0].Color : neutral;
        var source = OklchColor.FromColor(main);
        var overallOk = OklchColor.FromColor(neutral);
        var seamOk = OklchColor.FromColor(rightEdge);
        double coverage = pigments.Count > 0 ? Math.Clamp(pigments[0].Coverage / 0.13, 0, 1) : 0;
        // A little colored type on a gray sleeve can tint the ink without dyeing the whole panel.
        double presence = Math.Clamp((source.C - 0.012) / 0.050, 0, 1);
        double sourceMaxC = OklchColor.MaxSrgbChroma(source.L, source.H);
        double relativeChroma = sourceMaxC > 1e-4 ? Math.Clamp(source.C / sourceMaxC, 0, 1) : 0;
        // Preserve the cover's actual saturation mood: dusty/muted sleeves stay atmospheric instead
        // of saturating to 100% gamut corners as soon as source.C crosses 0.062.
        double saturationFidelity = Math.Clamp(0.16 + 1.08 * Math.Pow(relativeChroma, 0.92), 0, 1);
        double strength = presence * Math.Clamp(0.26 + 0.94 * Math.Pow(relativeChroma, 0.85), 0, 1);
        double dye = presence * coverage * saturationFidelity;
        var accent = pigments.Count > 1 ? pigments[1] : (Pigment?)null;
        var reflected = pigments.Count > 2 ? pigments[2] : (Pigment?)null;
        if (pigments.Count > 3 && pigments[3].Center.Y > reflected!.Value.Center.Y)
            reflected = pigments[3];

        // Cover-luminosity & seam-aware brightness adaptation:
        // Dark/nocturnal sleeves stay in deep velvet (stageLift = 0); twilight sleeves lift gently;
        // bright daylight chromatic covers (e.g. cerulean sky, coral, emerald) open smoothly so
        // the right stage bridges seamlessly across the album sleeve seam.
        double broadDominance = pigments.Count > 0 ? Math.Clamp((pigments[0].Coverage - 0.30) / 0.35, 0.0, 1.0) : 0.0;
        double seamOrOverallL = Math.Max(seamOk.L, overallOk.L);
        double coverL = source.L * (0.46 + 0.24 * broadDominance)
                      + seamOrOverallL * (0.34 - 0.14 * broadDominance)
                      + overallOk.L * (0.20 - 0.10 * broadDominance);
        double rawLift = Math.Clamp((coverL - 0.35) / 0.20, 0.0, 1.0);
        double smoothLift = rawLift * rawLift * (3.0 - 2.0 * rawLift);
        double areaSupport = pigments.Count > 0 ? Math.Clamp(pigments[0].Coverage / 0.28, 0.25, 1.0) : 0.25;
        // Helmholtz-Kohlrausch perceived brightness: vivid daylight pigments read noticeably brighter
        // than muted twilight mists at the same OKLCH L.
        double hkFactor = 0.72 + 0.28 * relativeChroma;
        double stageLift = pigments.Count > 0 ? Math.Clamp(smoothLift * areaSupport * hkFactor, 0.0, 1.0) : 0.0;

        double RelatedHue(Pigment? pigment)
        {
            if (pigment is not { } sample) return source.H;
            double distance = (sample.Hue - source.H + 540) % 360 - 180;
            double absDistance = Math.Abs(distance);
            // Neighbouring pigments warm or cool the dye. Dampen wide amber-on-moss averaging
            // so a warm lamp on dark foliage stays crisp forest + golden highlight instead of khaki mud.
            double proximity = Math.Max(0, 1 - absDistance / 105);
            double mudDamp = source.H is >= 105.0 and <= 155.0 &&
                             sample.Hue is >= 55.0 and <= 98.0 &&
                             absDistance > 34.0
                ? 0.65
                : 1.0;
            return (source.H + 0.49 * distance * proximity * mudDamp + 360.0) % 360.0;
        }

        // Balance stage chroma across the full 360-degree wheel and keep ~8-12% inside raw sRGB walls
        // so bright daylight stages stay velvety & photographic rather than harsh neon.
        Color Tone(double hue, double lightness, double saturation)
        {
            double gamutWall = OklchColor.MaxSrgbChroma(lightness, hue) * (0.94 - 0.04 * stageLift);
            double maxC = Math.Min(gamutWall, lightness * SampleStageChromaRatio(hue, stageLift));
            return new OklchColor(lightness, maxC * saturation, hue).ToColor();
        }

        Pigment? neighbour = null;
        for (int i = 1; i < pigments.Count; i++)
        {
            if (OklchColor.HueDistance(source.H, pigments[i].Hue) > 85) continue;
            neighbour = pigments[i];
            break;
        }
        double h = source.H;
        double bodyHue = RelatedHue(neighbour);
        double shade = RelatedHue(reflected);
        double stageH = RefineDarkStageHue(h, stageLift);
        double stageBodyHue = RefineDarkStageHue(bodyHue, stageLift);
        double stageShade = RefineDarkStageHue(shade, stageLift);
        double bodyRefinementDelta = OklchColor.HueDistance(bodyHue, stageBodyHue);
        // Add whisper-subtle cool/deep atmospheric separation at the far right edge without exceeding
        // single-pigment hue fidelity bounds.
        double endShift = presence >= 0.10 && bodyRefinementDelta < 1.8
            ? (stageBodyHue is >= 100.0 and <= 250.0 ? 1.5 : -1.5)
            : 0.0;
        double stageEndHue = (stageBodyHue + endShift + 360.0) % 360.0;

        double midCeiling = SampleLuminousMidCeiling(stageBodyHue);
        double deltaL = Math.Max(0.0, midCeiling - 0.260) * stageLift;

        double startL = 0.184 + deltaL * 0.92;
        double midL = 0.260 + deltaL;
        double endL = 0.208 + deltaL * 0.78;
        double orb1L = 0.246 + deltaL * 1.06;
        double orb2L = 0.306 + deltaL * 0.91;
        double orb3L = 0.260 + deltaL * 0.84;

        // Keep top FieldStart richly chromatic on bright covers so it never turns into a dark gray bar beside a bright sky.
        double startSat = (0.54 + 0.42 * stageLift) * dye;

        var fieldStart = Tone(stageH, startL, startSat);
        var fieldMid = Tone(stageBodyHue, midL, 0.98 * dye);
        var fieldEnd = Tone(stageEndHue, endL, 0.94 * dye);
        var keyLight = Tone(stageH, orb1L, (0.78 + 0.14 * stageLift) * dye);
        var colorLight = Tone(stageBodyHue, orb2L, 0.98 * dye);
        var reflectedLight = Tone(stageShade, orb3L, 0.92 * dye);

        // Preserve genuine secondary luminous highlights (e.g. tungsten floor lamp, amber window slit,
        // sunset glint, or cool moonlight) and darker shadow undertones for multi-pigment gallery lighting.
        Color? accentHighlight = null;
        Color? shadowUndertone = null;
        if (pigments.Count > 1 && presence >= 0.08)
        {
            int bestAccentIndex = -1;
            double bestAccentScore = 0.0;
            for (int i = 1; i < pigments.Count; i++)
            {
                var candidateOk = OklchColor.FromColor(pigments[i].Color);
                if (candidateOk.C < 0.032) continue;
                double hueGap = OklchColor.HueDistance(source.H, candidateOk.H);
                if (hueGap < 20.0) continue;
                double luminousBonus = 0.65 + 0.85 * Math.Clamp((candidateOk.L - 0.32) / 0.45, 0.0, 1.0);
                double score = Math.Pow(pigments[i].Weight, 0.65)
                             * Math.Min(1.0, hueGap / 65.0)
                             * luminousBonus
                             * Math.Min(1.2, candidateOk.C / 0.075);
                if (score > bestAccentScore)
                {
                    bestAccentScore = score;
                    bestAccentIndex = i;
                }
            }

            if (bestAccentIndex >= 0)
            {
                var accentOk = OklchColor.FromColor(pigments[bestAccentIndex].Color);
                double accentHue = RefineDarkStageHue(accentOk.H, stageLift * 0.45);
                double accentL = Math.Clamp(0.34 + deltaL * 0.65 + Math.Max(0.0, accentOk.L - 0.50) * 0.14, 0.32, 0.46);
                double accentC = Math.Min(
                    OklchColor.MaxSrgbChroma(accentL, accentHue) * 0.84,
                    Math.Clamp(accentOk.C * 0.82, 0.040, 0.105));
                accentHighlight = new OklchColor(accentL, accentC, accentHue).ToColor();
            }

            int bestShadowIndex = -1;
            double bestShadowScore = 0.0;
            for (int i = 1; i < pigments.Count; i++)
            {
                if (i == bestAccentIndex) continue;
                var candidateOk = OklchColor.FromColor(pigments[i].Color);
                if (candidateOk.C < 0.022 || candidateOk.L > 0.62) continue;
                double hueGap = OklchColor.HueDistance(source.H, candidateOk.H);
                if (hueGap < 18.0) continue;
                double darkBonus = 0.70 + 0.60 * Math.Clamp((0.58 - candidateOk.L) / 0.38, 0.0, 1.0);
                double score = Math.Pow(pigments[i].Weight, 0.70) * darkBonus;
                if (score > bestShadowScore)
                {
                    bestShadowScore = score;
                    bestShadowIndex = i;
                }
            }

            if (bestShadowIndex >= 0)
            {
                var shadowOk = OklchColor.FromColor(pigments[bestShadowIndex].Color);
                double shadowHue = RefineDarkStageHue(shadowOk.H, 0.0);
                double shadowL = Math.Clamp(0.165 + deltaL * 0.45, 0.135, 0.240);
                double shadowC = Math.Min(
                    OklchColor.MaxSrgbChroma(shadowL, shadowHue) * 0.82,
                    Math.Min(0.068, shadowOk.C * 0.72));
                shadowUndertone = new OklchColor(shadowL, shadowC, shadowHue).ToColor();
            }
        }

        // Adaptive foreground ink hierarchy:
        // Deep stages carry jewel-saturated album ink; bright luminous stages purify smoothly toward
        // crystalline tinted pearl so lyrics stay crisp and effortlessly readable against open daylight colors.
        double inkL = 0.74, inkC = 0;
        for (int i = 0; i <= 9; i++)
        {
            double l = 0.74 + 0.018 * i;
            double c = OklchColor.MaxSrgbChroma(l, bodyHue);
            if (c <= inkC) continue;
            inkL = l;
            inkC = c;
        }
        double targetSungL = Math.Min(0.958, 0.90 + (inkL - 0.90) * strength + stageLift * 0.115);
        double sungMaxC = OklchColor.MaxSrgbChroma(targetSungL, bodyHue);
        double targetSungC = Math.Min(0.20, Math.Min(inkC * 0.92, sungMaxC * (0.94 - 0.12 * stageLift))) * strength;
        var ink = new OklchColor(targetSungL, targetSungC, bodyHue);
        var sung = ink.ToColor();
        double minSungOnOrb = 6.0 - 0.55 * stageLift;
        while (ink.L < 0.985 &&
               (PanelArtworkPalettePolicy.ContrastRatio(sung, colorLight) < minSungOnOrb ||
                PanelArtworkPalettePolicy.ContrastRatio(sung, fieldMid) < 6.0))
        {
            double nextL = Math.Min(0.985, ink.L + 0.008);
            double nextC = Math.Min(ink.C, OklchColor.MaxSrgbChroma(nextL, bodyHue) * 0.95);
            ink = new OklchColor(nextL, nextC, bodyHue);
            sung = ink.ToColor();
        }

        static Color CompositeOver(Color fg, Color bg) => Mix(bg, fg, fg.A / 255.0);

        double unsungL = 0.805 + 0.115 * stageLift;
        double unsungAlphaD = 0xC2 + (0xDC - 0xC2) * stageLift;
        Color BuildUnsung(double l, double alphaD) =>
            Alpha(Tone(bodyHue, Math.Clamp(l, 0.78, 0.985), 0.28 * strength * (1.0 - 0.30 * stageLift)),
                (byte)Math.Clamp(Math.Round(alphaD), 0xB8, 0xEE));
        var unsung = BuildUnsung(unsungL, unsungAlphaD);
        while ((PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(unsung, colorLight), colorLight) < 4.55 ||
                PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(unsung, fieldMid), fieldMid) < 4.55) &&
               (unsungL < 0.98 || unsungAlphaD < 0xEE))
        {
            unsungL = Math.Min(0.98, unsungL + 0.014);
            unsungAlphaD = Math.Min(0xEE, unsungAlphaD + 4.0);
            unsung = BuildUnsung(unsungL, unsungAlphaD);
        }

        // Preserve clear visual separation between active sung lyrics and upcoming unsung mist.
        double unsungShownL = OklchColor.FromColor(CompositeOver(unsung, fieldMid)).L;
        while (ink.L < 0.990 && ink.L < unsungShownL + 0.075)
        {
            double nextL = Math.Min(0.990, ink.L + 0.008);
            double nextC = Math.Min(ink.C, OklchColor.MaxSrgbChroma(nextL, bodyHue) * 0.92);
            ink = new OklchColor(nextL, nextC, bodyHue);
            sung = ink.ToColor();
        }

        double peakL = Math.Min(0.996, Math.Max(0.968, ink.L + 0.018));
        double peakMaxC = OklchColor.MaxSrgbChroma(peakL, bodyHue);
        double peakC = Math.Min(ink.C * 0.62, peakMaxC * 0.65) * strength;
        var lyricPeak = new OklchColor(peakL, peakC, bodyHue).ToColor();

        double contextL = 0.895 + 0.080 * stageLift;
        byte contextAlpha = (byte)Math.Clamp(Math.Round(0xEE + (0xFA - 0xEE) * stageLift), 0xE8, 0xFA);
        var lyricContext = Alpha(Tone(h, Math.Min(0.985, contextL), 0.24 * strength * (1.0 - 0.35 * stageLift)), contextAlpha);

        double dockL = 0.96 + 0.032 * stageLift;
        byte dockAlpha = (byte)Math.Clamp(Math.Round(0xF3 + (0xFC - 0xF3) * stageLift), 0xF0, 0xFC);
        var dockInk = Alpha(Tone(h, Math.Min(0.995, dockL), 0.14 * dye * (1.0 - 0.35 * stageLift)), dockAlpha);

        var palette = BuildFromColor(main, accent?.Color, isLightCover: false,
            isChromatic: pigments.Count > 0, reflected?.Color);
        return palette with
        {
            FieldStart = fieldStart,
            FieldMid = fieldMid,
            FieldEnd = fieldEnd,
            SeamColor = fieldMid,
            Orb1Core = keyLight,
            Orb2Core = colorLight,
            Orb3Core = reflectedLight,
            AccentCenter = accent?.Center ?? (pigments.Count > 0 && coverage < 1 ? pigments[0].Center : null),
            ReflectionCenter = reflected?.Center,
            AccentHighlight = accentHighlight,
            ShadowUndertone = shadowUndertone,
            OuterAura = Alpha(Tone(stageH, Math.Min(0.56, 0.40 + deltaL * 0.78), 0.74 * dye), 0x34),
            CardBorder = Alpha(Tone(stageH, Math.Min(0.68, 0.50 + deltaL * 0.80), 0.52 * dye), 0x28),
            CardTopSheen = Alpha(Tone(stageH, Math.Min(0.56, 0.36 + deltaL * 0.92), 0.72 * dye), 0x2C),
            LyricSung = sung,
            LyricPeak = lyricPeak,
            LyricUnsung = unsung,
            LyricContext = lyricContext,
            LyricHalo = Alpha(sung, 0x36),
            DockInk = dockInk
        };
    }

    /// <summary>
    /// Builds a complete harmonised palette from a resolved dominant color and cover luminance mood.
    /// Publicly callable for deterministic unit testing without bitmap allocation.
    /// </summary>
    public static ColorFieldPalette BuildFromColor(
        Color dominant,
        Color? secondaryHint,
        bool isLightCover,
        bool isChromatic,
        Color? tertiaryHint = null,
        double dominanceRatio = 1.0)
    {
        ToHsl(dominant, out double h, out double s, out double l);

        if (isLightCover)
        {
            // Luminous sunlit gallery paper harmonised with the cover's bright sky/backdrop tint,
            // kissed by whisper-soft watercolor light orbs pulled from the cover's genuine accents.
            double paperHue = s < 0.04 ? 38.0 : h;
            double paperSat = Math.Clamp(s * 0.20, 0.015, 0.068);
            var start = FromHsl(paperHue, paperSat, 0.922);
            var mid = FromHsl(paperHue, Math.Min(0.085, paperSat + 0.012), 0.870);
            var end = FromHsl(paperHue, Math.Min(0.105, paperSat + 0.018), 0.816);
            var seam = Mix(start, mid, 0.25);

            // Pull genuine harmonic pastel light washes from the cover's chromatic accents when present
            bool hasAccent1 = secondaryHint is { A: >= 128 } a1 && GetSaturation(a1) >= 0.14;
            bool hasAccent2 = tertiaryHint is { A: >= 128 } a2 && GetSaturation(a2) >= 0.14;

            double lightOrb1Hue = paperHue, lightOrb1Sat = paperSat * 0.65, lightOrb1L = 0.965;
            double lightOrb2Hue = (paperHue + 24) % 360, lightOrb2Sat = Math.Min(0.18, paperSat + 0.05), lightOrb2L = 0.785;
            double lightOrb3Hue = (paperHue + 338) % 360, lightOrb3Sat = Math.Min(0.16, paperSat + 0.04), lightOrb3L = 0.945;
            double accentHueForUi = paperHue;
            double accentSatForUi = Math.Clamp(s * 0.60, 0.10, 0.30);

            if (hasAccent1)
            {
                ToHsl(secondaryHint!.Value, out double ah1, out double as1, out _);
                accentHueForUi = ah1;
                accentSatForUi = Math.Clamp(as1 * 0.78, 0.28, 0.62);
                lightOrb1Hue = ah1;
                lightOrb1Sat = Math.Clamp(as1 * 0.56, 0.24, 0.46);
                lightOrb1L = 0.835;
            }
            if (hasAccent2)
            {
                ToHsl(tertiaryHint!.Value, out double ah2, out double as2, out _);
                lightOrb2Hue = ah2;
                lightOrb2Sat = Math.Clamp(as2 * 0.50, 0.20, 0.40);
                lightOrb2L = 0.825;
            }
            else if (hasAccent1)
            {
                lightOrb2Hue = (accentHueForUi + 28) % 360;
                lightOrb2Sat = Math.Clamp(accentSatForUi * 0.38, 0.12, 0.26);
                lightOrb2L = 0.835;
            }

            var orb1 = FromHsl(lightOrb1Hue, lightOrb1Sat, lightOrb1L);
            var orb2 = FromHsl(lightOrb2Hue, lightOrb2Sat, lightOrb2L);
            var orb3 = FromHsl(lightOrb3Hue, lightOrb3Sat, lightOrb3L);

            var inkSung = Color.FromRgb(0x16, 0x15, 0x14);
            var inkPeak = FromHsl(accentHueForUi, Math.Clamp(accentSatForUi * 0.85, 0.14, 0.46), 0.22);
            var inkUnsung = Color.FromArgb(0x5C, 0x1C, 0x19, 0x17);
            var inkContext = Color.FromArgb(0xA6, 0x1E, 0x1B, 0x19);
            var lightProgTail = hasAccent1
                ? Alpha(FromHsl(accentHueForUi, Math.Clamp(accentSatForUi * 0.90, 0.28, 0.58), 0.48), 0xE6)
                : Color.FromArgb(0xD6, 0x58, 0x5A, 0x5C);

            return new ColorFieldPalette(
                IsLightSurface: true,
                FieldStart: start,
                FieldMid: mid,
                FieldEnd: end,
                SeamColor: seam,
                Orb1Core: orb1,
                Orb2Core: orb2,
                Orb3Core: orb3,
                OuterAura: Alpha(Mix(hasAccent1 ? orb1 : mid, Colors.White, 0.20), 0x44),
                CardBorder: Color.FromArgb(0xAE, 0xFF, 0xFF, 0xFF),
                CardTopSheen: Color.FromArgb(0xD2, 0xFF, 0xFF, 0xFF),
                LyricSung: inkSung,
                LyricPeak: inkPeak,
                LyricUnsung: inkUnsung,
                LyricContext: inkContext,
                LyricHalo: Color.FromArgb(0x64, 0xFF, 0xFF, 0xFF),
                DockBackground: Color.FromArgb(0x00, start.R, start.G, start.B),
                DockBorder: Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF),
                DockInk: Color.FromArgb(0xBC, 0x18, 0x16, 0x15),
                DockInkStrong: Color.FromRgb(0x14, 0x13, 0x12),
                DockHover: Color.FromArgb(0x16, 0x18, 0x16, 0x15),
                OrbButtonStart: Color.FromArgb(0x18, 0x18, 0x16, 0x14),
                OrbButtonEnd: Color.FromArgb(0x0D, 0x18, 0x16, 0x14),
                OrbButtonBorder: Color.FromArgb(0x5A, 0xFF, 0xFF, 0xFF),
                OrbButtonInk: Color.FromRgb(0x14, 0x13, 0x12),
                ProgressTrack: Color.FromArgb(0x22, 0x1A, 0x17, 0x15),
                ProgressTail: lightProgTail,
                ProgressTip: Color.FromRgb(0x22, 0x1F, 0x1D),
                ProgressGlow: Color.FromArgb(0x88, 0xFF, 0xFA, 0xF4),
                HeartActive: Color.FromRgb(0xD9, 0x45, 0x45));
        }

        if (!isChromatic)
        {
            // Deep monochrome / noir cover -> sculpted smoked-slate gallery field with subtle silver-ice drift
            double slateHue = s > 0.02 ? h : 216.0;
            double slateSat = Math.Clamp(s * 0.5, 0.04, 0.14);
            var start = FromHsl(slateHue, slateSat, 0.185);
            var mid = FromHsl(slateHue, slateSat, 0.130);
            var end = FromHsl(slateHue, slateSat * 0.9, 0.085);
            var seam = Mix(start, mid, 0.35);

            var orb1 = FromHsl(slateHue, Math.Min(0.24, slateSat + 0.08), 0.34);
            var orb2 = FromHsl((slateHue + 28) % 360, Math.Min(0.20, slateSat + 0.06), 0.12);
            var orb3 = FromHsl((slateHue + 335) % 360, Math.Min(0.22, slateSat + 0.06), 0.28);

            return new ColorFieldPalette(
                IsLightSurface: false,
                FieldStart: start,
                FieldMid: mid,
                FieldEnd: end,
                SeamColor: seam,
                Orb1Core: orb1,
                Orb2Core: orb2,
                Orb3Core: orb3,
                OuterAura: Alpha(orb1, 0x4A),
                CardBorder: Color.FromArgb(0x36, 0xE6, 0xEE, 0xFA),
                CardTopSheen: Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF),
                LyricSung: Colors.White,
                LyricPeak: Color.FromRgb(0xE8, 0xF2, 0xFF),
                LyricUnsung: Color.FromArgb(0x62, 0xE2, 0xEC, 0xFA),
                LyricContext: Color.FromArgb(0xEA, 0xE6, 0xEE, 0xFA),
                LyricHalo: Color.FromArgb(0x66, 0xC8, 0xDC, 0xF4),
                DockBackground: Color.FromArgb(0x00, end.R, end.G, end.B),
                DockBorder: Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
                DockInk: Color.FromArgb(0xD2, 0xE6, 0xEE, 0xFA),
                DockInkStrong: Colors.White,
                DockHover: Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF),
                OrbButtonStart: Color.FromArgb(0x2B, 0xF0, 0xF5, 0xFC),
                OrbButtonEnd: Color.FromArgb(0x15, 0xE6, 0xEE, 0xFA),
                OrbButtonBorder: Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF),
                OrbButtonInk: Colors.White,
                ProgressTrack: Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF),
                ProgressTail: Color.FromArgb(0xCC, 0xB8, 0xC8, 0xDC),
                ProgressTip: Colors.White,
                ProgressGlow: Color.FromArgb(0x96, 0xD2, 0xE4, 0xFA),
                HeartActive: Color.FromRgb(0xF5, 0x67, 0x76));
        }

        // Rich Chromatic Rothko Album Color Field (e.g. 云端飞行 crimson, 流年 wine-ruby, Hamilton burnished gold, cobalt, emerald!)
        bool isWarmGold = h >= 34 && h <= 66;
        bool isTerracottaSkin = h >= 12 && h < 34;
        // Shift pure yellow/gold slightly toward burnished amber-bronze so dark shades stay regal gold-espresso instead of olive-brown!
        double baseHue = isWarmGold ? 34.0 + (h - 34.0) * 0.34 : h;

        // Polychromatic / multi-hue covers soften base field saturation smoothly so the slab harmonizes
        // with every color in the artwork instead of forcing one random hue into muddy hyper-saturation.
        double cohesion = Math.Clamp(dominanceRatio, 0.25, 1.0);
        double cohesionScale = 0.62 + 0.38 * cohesion;
        double fieldSat;
        if (isWarmGold)
        {
            fieldSat = Math.Clamp(s * 0.94 * cohesionScale, 0.44, 0.78);
        }
        else if (isTerracottaSkin)
        {
            // Prevent orange/peach/skin hues from turning into muddy rust-brown at dark lightness;
            // hold them in refined smoked-espresso / warm velvet umber.
            fieldSat = Math.Clamp(s * 0.68 * cohesionScale, 0.16, 0.44);
        }
        else
        {
            fieldSat = Math.Clamp(s * 0.96 * cohesionScale, 0.22, 0.78);
        }

        // Protect bright yellow/green hues from washing out white lyrics while keeping rich warm glow on gold
        double hueLightPenalty = isWarmGold ? -0.018 : ((h > 66 && h <= 165) ? -0.042 : 0.0);
        double startL = Math.Clamp(0.244 + hueLightPenalty, 0.185, 0.255);
        double midL = Math.Clamp(0.164 + hueLightPenalty * 0.7, 0.125, 0.175);
        double endL = Math.Clamp(0.095 + hueLightPenalty * 0.4, 0.075, 0.108);

        var cStart = FromHsl(baseHue, fieldSat, startL);
        var cMid = FromHsl((baseHue + 356) % 360, Math.Min(0.82, fieldSat * 1.04), midL);
        var cEnd = FromHsl((baseHue + 350) % 360, Math.Min(0.84, fieldSat * 1.06), endL);
        var cSeam = Mix(cStart, cMid, 0.34);

        // Secondary harmonious orb hue (pull authentic counter-hue from cover when distinct!)
        double h2 = isWarmGold ? 24.0 : (baseHue + 24) % 360;
        double s2 = fieldSat;
        if (!isWarmGold && secondaryHint is { A: >= 128 } sec)
        {
            ToHsl(sec, out double sh, out double ss, out _);
            if (ss >= 0.16)
            {
                h2 = sh;
                s2 = Math.Clamp(ss * 0.85, 0.28, 0.72);
            }
        }
        double h3 = isWarmGold ? 32.0 : (baseHue + 338) % 360;
        double s3 = fieldSat;
        if (!isWarmGold && tertiaryHint is { A: >= 128 } tert)
        {
            ToHsl(tert, out double th, out double ts, out _);
            if (ts >= 0.16)
            {
                h3 = th;
                s3 = Math.Clamp(ts * 0.78, 0.24, 0.66);
            }
        }

        double orb1Hue = isWarmGold ? 41.0 : baseHue;
        var cOrb1 = FromHsl(orb1Hue, Math.Min(0.88, fieldSat * 1.15), Math.Clamp(0.47 + hueLightPenalty, 0.36, 0.50));
        var cOrb2 = FromHsl(h2, Math.Min(0.80, s2 * 0.96), Math.Clamp(0.27 + hueLightPenalty * 0.5, 0.20, 0.32));
        var cOrb3 = FromHsl(h3, Math.Min(0.78, s3 * 0.94), Math.Clamp(0.40 + hueLightPenalty, 0.30, 0.44));

        // Tinted pearl-white & luminous jewel-peak lyric colors (vivid inter-character color transition + >= 8.5:1 contrast!)
        var lyricTint = FromHsl(orb1Hue, Math.Min(0.78, fieldSat * 0.95), 0.85);
        var lyricPeak = FromHsl((orb1Hue + 6) % 360, Math.Min(0.90, fieldSat * 1.06), 0.78);
        var lyricUnsungBase = Mix(lyricTint, Colors.White, 0.26);
        var lyricContextBase = Mix(lyricTint, Colors.White, 0.44);
        var lyricHaloBase = FromHsl(orb1Hue, Math.Min(0.92, fieldSat * 1.12), 0.68);

        var orbDiscTop = Mix(lyricTint, Colors.White, 0.68);
        var orbDiscBottom = Mix(lyricTint, Colors.White, 0.48);

        var progTail = FromHsl(orb1Hue, Math.Min(0.84, fieldSat * 1.05), 0.74);
        var edgeTint = Mix(lyricTint, Colors.White, 0.52);

        return new ColorFieldPalette(
            IsLightSurface: false,
            FieldStart: cStart,
            FieldMid: cMid,
            FieldEnd: cEnd,
            SeamColor: cSeam,
            Orb1Core: cOrb1,
            Orb2Core: cOrb2,
            Orb3Core: cOrb3,
            OuterAura: Alpha(cOrb1, 0x58),
            CardBorder: Alpha(edgeTint, 0x34),
            CardTopSheen: Alpha(Mix(edgeTint, Colors.White, 0.35), 0x48),
            LyricSung: Colors.White,
            LyricPeak: lyricPeak,
            LyricUnsung: Alpha(lyricUnsungBase, 0x66),
            LyricContext: Alpha(lyricContextBase, 0xEE),
            LyricHalo: Alpha(lyricHaloBase, 0x76),
            DockBackground: Color.FromArgb(0x00, cEnd.R, cEnd.G, cEnd.B),
            DockBorder: Alpha(edgeTint, 0x26),
            DockInk: Alpha(Mix(lyricTint, Colors.White, 0.50), 0xD6),
            DockInkStrong: Colors.White,
            DockHover: Alpha(edgeTint, 0x22),
            OrbButtonStart: Alpha(orbDiscTop, 0x2C),
            OrbButtonEnd: Alpha(orbDiscBottom, 0x14),
            OrbButtonBorder: Alpha(Mix(edgeTint, Colors.White, 0.30), 0x36),
            OrbButtonInk: Colors.White,
            ProgressTrack: Alpha(lyricUnsungBase, 0x22),
            ProgressTail: Alpha(progTail, 0xDA),
            ProgressTip: Colors.White,
            ProgressGlow: Alpha(lyricHaloBase, 0x86),
            HeartActive: Color.FromRgb(0xFF, 0x6B, 0x7B));
    }

    private readonly record struct CoverSample(
        Color Dominant,
        Color? Secondary,
        bool IsLightGalleryCover,
        bool IsChromatic,
        Color? Tertiary = null,
        double DominanceRatio = 1.0,
        Color? PaperTint = null,
        IReadOnlyList<Pigment>? Pigments = null,
        Color RightEdge = default);

    private sealed class CachedCoverAnalysis
    {
        public bool HasAlbumLights;
        public bool AlbumLightsValid;
        public CoverSample AlbumLightsSample;
        public bool HasLegacy;
        public bool LegacyValid;
        public CoverSample LegacySample;
    }

    private static readonly ConditionalWeakTable<BitmapSource, CachedCoverAnalysis> FrozenCoverCache = new();

    private static bool TryAnalyzeCover(ImageSource? image, bool useAlbumLights, out CoverSample result)
    {
        result = default;
        if (image is not BitmapSource bitmap || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            return false;

        bool isFrozen = bitmap.IsFrozen;
        CachedCoverAnalysis? cacheEntry = null;
        if (isFrozen)
        {
            cacheEntry = FrozenCoverCache.GetOrCreateValue(bitmap);
            lock (cacheEntry)
            {
                if (useAlbumLights && cacheEntry.HasAlbumLights)
                {
                    result = cacheEntry.AlbumLightsSample;
                    return cacheEntry.AlbumLightsValid;
                }
                if (!useAlbumLights && cacheEntry.HasLegacy)
                {
                    result = cacheEntry.LegacySample;
                    return cacheEntry.LegacyValid;
                }
            }
        }

        byte[]? rentedPixels = null;
        try
        {
            BitmapSource source = bitmap.Format == PixelFormats.Bgra32
                ? bitmap
                : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
            source = new TransformedBitmap(source,
                new ScaleTransform((double)SampleSide / source.PixelWidth, (double)SampleSide / source.PixelHeight));

            int width = source.PixelWidth;
            int height = source.PixelHeight;
            int stride = width * 4;
            int byteCount = stride * height;
            rentedPixels = ArrayPool<byte>.Shared.Rent(byteCount);
            source.CopyPixels(rentedPixels, stride, 0);
            var pixels = rentedPixels.AsSpan(0, byteCount);

            Span<Bucket> buckets = stackalloc Bucket[24];
            Span<Bucket> accentBuckets = stackalloc Bucket[24];
            Span<Bucket> fallbackAccentBuckets = stackalloc Bucket[24];
            var overall = new Bucket();
            var rightEdge = new Bucket();
            var brightBackdrop = new Bucket();
            int visible = 0;
            int brightNeutralPixels = 0;
            int airyLightPixels = 0;
            int darkPixels = 0;
            int topVisible = 0;
            int topBrightNeutral = 0;
            double totalLuma = 0;
            double totalChromaticWeight = 0;

            int topThirdLimit = height / 3;
            int perimTop = (int)(height * 0.18);
            int perimBottom = (int)(height * 0.82);
            int rightEdgeStart = (int)(width * 0.72);
            int perimLeft = (int)(width * 0.18);

            for (int y = 0; y < height; y++)
            {
                bool isTopThird = y < topThirdLimit;
                bool isPerimeterY = y < perimTop || y >= perimBottom;
                int rowOffset = y * stride;
                for (int x = 0; x < width; x++)
                {
                    int idx = rowOffset + x * 4;
                    byte a = pixels[idx + 3];
                    if (a < 128) continue;

                    byte b = pixels[idx];
                    byte g = pixels[idx + 1];
                    byte r = pixels[idx + 2];
                    var color = Color.FromRgb(r, g, b);
                    double w = a / 255.0;

                    visible++;
                    if (isTopThird) topVisible++;
                    double luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
                    totalLuma += luma;
                    overall.Add(color, w);

                    bool isRightEdge = x >= rightEdgeStart;
                    bool isPerimeter = isRightEdge || isPerimeterY || x < perimLeft;
                    bool isCenterPortraitZone = !isPerimeter;

                    if (isRightEdge)
                        rightEdge.Add(color, w);

                    int max = Math.Max(r, Math.Max(g, b));
                    int min = Math.Min(r, Math.Min(g, b));
                    int spread = max - min;
                    ToHsl(color, out double hue, out double sat, out double light);

                    // Bright neutral / overcast daylight sky / pastel paper backdrop pixels
                    bool isBrightAiry = luma >= 0.72 && (spread <= 46 || sat <= 0.24);
                    if (isBrightAiry)
                    {
                        brightNeutralPixels++;
                        if (isTopThird) topBrightNeutral++;
                        brightBackdrop.Add(color, w * (isRightEdge ? 1.4 : 1.0));
                    }
                    if (luma >= 0.58 && (spread <= 48 || sat <= 0.25))
                    {
                        airyLightPixels++;
                    }
                    if (luma < 0.36)
                    {
                        darkPixels++;
                    }

                    if (useAlbumLights) continue;

                    int bin = Math.Clamp((int)(hue / 15.0) % 24, 0, 23);
                    if (spread < 12) continue;

                    double chromaWeight = (spread / 255.0) * (0.42 + 0.58 * sat);
                    double midtoneWeight = Math.Max(0.18, 1.0 - Math.Abs(light - 0.46) * 0.85);
                    double spatialWeight = isRightEdge ? 1.55 : (isPerimeter ? 1.25 : 1.0);

                    // Gently down-weight central skin/hair orange hues so outdoor/studio portraits
                    // harmonize with their environment/outfit/accents rather than turning into a forehead-brown card.
                    bool isCentralSkinTone = isCenterPortraitZone && hue >= 10 && hue <= 34 && sat >= 0.18 && sat <= 0.72 && light >= 0.28 && light <= 0.78;
                    double skinFactor = isCentralSkinTone ? 0.52 : 1.0;

                    double weight = w * (0.24 + chromaWeight) * midtoneWeight * spatialWeight * skinFactor;
                    buckets[bin].Add(color, weight);
                    totalChromaticWeight += weight;

                    // Accent buckets for light-gallery watercolor orbs: separate fresh graphic/foliage/sky accents
                    // from warm skin/hair orange (10..35°) so portraits echo their clothing, hat, foliage, or lettering
                    // instead of skin-brown, while still falling back cleanly on purely warm orange/coral covers.
                    double accentWeight = w * chromaWeight * Math.Max(0.28, 1.0 - Math.Abs(light - 0.48) * 0.75);
                    if (accentWeight > 0.03)
                    {
                        bool isSkinOrange = hue >= 10 && hue <= 35;
                        if (isSkinOrange)
                            fallbackAccentBuckets[bin].Add(color, accentWeight);
                        else
                            accentBuckets[bin].Add(color, accentWeight);
                    }
                }
            }

            if (visible == 0)
            {
                CacheResult(cacheEntry, useAlbumLights, valid: false, default);
                return false;
            }

            double avgLuma = totalLuma / visible;
            double brightRatio = (double)brightNeutralPixels / visible;
            double airyLightRatio = (double)airyLightPixels / visible;
            double topBrightRatio = topVisible > 0 ? (double)topBrightNeutral / topVisible : 0;
            Color rightColor = rightEdge.Count > 0 ? rightEdge.Average : overall.Average;
            double rightLuma = (0.299 * rightColor.R + 0.587 * rightColor.G + 0.114 * rightColor.B) / 255.0;
            int rightSpread = Math.Max(rightColor.R, Math.Max(rightColor.G, rightColor.B)) -
                              Math.Min(rightColor.R, Math.Min(rightColor.G, rightColor.B));

            // Detect bright gallery / polaroid / studio-paper AND bright white-sky daylight covers (e.g. 告诉我, emergency contact)
            bool isLightGallery = (brightRatio >= 0.40 && avgLuma >= 0.48) ||
                                  (rightLuma >= 0.72 && rightSpread <= 42 && avgLuma >= 0.44) ||
                                  (brightRatio >= 0.24 && topBrightRatio >= 0.45 && avgLuma >= 0.48) ||
                                  (brightRatio >= 0.28 && avgLuma >= 0.52);

            Color paperSeed = brightBackdrop.Count > 0
                ? brightBackdrop.Average
                : Mix(rightColor, overall.Average, 0.35);
            if (useAlbumLights)
            {
                bool sunlitAlabaster = avgLuma >= 0.70 && brightRatio >= 0.56 && airyLightRatio >= 0.76;
                var overallOk = OklchColor.FromColor(overall.Average);
                var rightOk = OklchColor.FromColor(rightColor);
                // High-key airy pastel sleeves (e.g. pale baby-blue sky, blush pink, mint cream) carry
                // gentle chroma across a bright canvas and harmonize naturally onto pastel gallery paper.
                bool airyPastel = avgLuma >= 0.76 &&
                                  overallOk.L >= 0.82 &&
                                  overallOk.C <= 0.088 &&
                                  rightOk.L >= 0.78 &&
                                  (double)darkPixels / visible <= 0.08;
                Color? paperAccent = null;
                Color? paper = brightRatio >= 0.72 || sunlitAlabaster
                    ? ResolvePaperTint(pixels, visible, paperSeed, sunlitAlabaster ? 0.20 : 0.08, out paperAccent)
                    : airyPastel
                        ? Mix(rightColor, overall.Average, 0.45)
                        : null;
                var pigments = paper.HasValue ? Array.Empty<Pigment>() : ExtractPigments(pixels, width, height, visible);
                result = new CoverSample(overall.Average, paperAccent, isLightGallery, pigments.Length > 0,
                    PaperTint: paper, Pigments: pigments, RightEdge: rightColor);
                CacheResult(cacheEntry, useAlbumLights: true, valid: true, result);
                return true;
            }

            var ranked = PickDistinctBuckets(buckets, Math.Max(3, (int)(visible * 0.018)));
            Bucket? best = ranked.First;
            Bucket? second = ranked.Second;
            Bucket? third = ranked.Third;

            if (isLightGallery)
            {
                // Seed paper surface from the clean bright sky/backdrop pixels so it joins seamlessly across the seam
                int minAccentPixels = Math.Max(3, (int)(visible * 0.012));
                var freshAccents = PickDistinctBuckets(accentBuckets, minAccentPixels);
                var warmAccents = PickDistinctBuckets(fallbackAccentBuckets, minAccentPixels);
                Color? accent1 = freshAccents.First?.Average ?? warmAccents.First?.Average ?? best?.Average;
                Color? accent2 = freshAccents.Second?.Average ?? warmAccents.First?.Average ?? second?.Average;
                if (accent1.HasValue && accent2.HasValue && accent1.Value == accent2.Value)
                    accent2 = second?.Average;
                result = new CoverSample(
                    Dominant: paperSeed,
                    Secondary: accent1,
                    IsLightGalleryCover: true,
                    IsChromatic: false,
                    Tertiary: accent2,
                    DominanceRatio: 1.0);
                CacheResult(cacheEntry, useAlbumLights: false, valid: true, result);
                return true;
            }

            if (best is { } bestBucket)
            {
                double dominance = totalChromaticWeight > 0 ? Math.Clamp(bestBucket.Weight / totalChromaticWeight, 0.2, 1.0) : 1.0;
                result = new CoverSample(
                    Dominant: bestBucket.Average,
                    Secondary: second?.Average,
                    IsLightGalleryCover: false,
                    IsChromatic: true,
                    Tertiary: third?.Average,
                    DominanceRatio: dominance);
                CacheResult(cacheEntry, useAlbumLights: false, valid: true, result);
                return true;
            }

            result = new CoverSample(overall.Average, null, IsLightGalleryCover: false, IsChromatic: false);
            CacheResult(cacheEntry, useAlbumLights: false, valid: true, result);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            if (rentedPixels is not null)
                ArrayPool<byte>.Shared.Return(rentedPixels);
        }
    }

    private static void CacheResult(CachedCoverAnalysis? entry, bool useAlbumLights, bool valid, CoverSample sample)
    {
        if (entry is null) return;
        lock (entry)
        {
            if (useAlbumLights)
            {
                entry.AlbumLightsSample = sample;
                entry.AlbumLightsValid = valid;
                entry.HasAlbumLights = true;
            }
            else
            {
                entry.LegacySample = sample;
                entry.LegacyValid = valid;
                entry.HasLegacy = true;
            }
        }
    }

    private static Color? ResolvePaperTint(ReadOnlySpan<byte> pixels, int visible, Color paper, double maxColoredAreaRatio, out Color? accentTint)
    {
        accentTint = null;
        Span<Bucket> ink = stackalloc Bucket[24];
        double coloredArea = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] < 128) continue;
            var color = Color.FromRgb(pixels[i + 2], pixels[i + 1], pixels[i]);
            // Compare chromatic differences to the paper itself. An ivory sheet should
            // remain ivory when large areas differ only in brightness.
            int r = color.R - paper.R, g = color.G - paper.G, b = color.B - paper.B;
            int spread = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
            coloredArea += Math.Clamp((spread - 8) / 42.0, 0, 1);
            int inkChroma = Math.Max(color.R, Math.Max(color.G, color.B)) - Math.Min(color.R, Math.Min(color.G, color.B));
            if (inkChroma < 6) continue;
            ToHsl(color, out double hue, out _, out double lightness);
            if (lightness >= 0.95) continue;
            int bin = (int)(hue / 15.0) % ink.Length;
            ink[bin].Add(color, 1);
        }

        if (coloredArea >= visible * maxColoredAreaRatio) return null;
        var printedInk = PickDistinctBuckets(ink, Math.Max(3, (int)(visible * 0.025))).First;
        if (printedInk is { } printedBucket)
        {
            var inkColor = printedBucket.Average;
            var inkOk = OklchColor.FromColor(inkColor);
            var paperOk = OklchColor.FromColor(paper);
            if (inkOk.C >= 0.040 && (paperOk.C < 0.015 || OklchColor.HueDistance(inkOk.H, paperOk.H) >= 12.0 || inkOk.C >= paperOk.C * 2.2))
                accentTint = inkColor;
        }
        if (OklchColor.FromColor(paper).C >= 0.012) return paper;
        return printedInk?.Average ?? paper;
    }

    private static (Bucket? First, Bucket? Second, Bucket? Third) PickDistinctBuckets(ReadOnlySpan<Bucket> buckets, int minCount)
    {
        int n = buckets.Length;
        Span<int> candBins = stackalloc int[n];
        Span<double> candScores = stackalloc double[n];
        int candCount = 0;

        for (int i = 0; i < n; i++)
        {
            ref readonly var b = ref buckets[i];
            if (b.Count < minCount) continue;
            double prev = buckets[(i - 1 + n) % n].Weight;
            double next = buckets[(i + 1) % n].Weight;
            double score = b.Weight + (prev + next) * 0.55;

            int insertAt = candCount;
            while (insertAt > 0 && score > candScores[insertAt - 1])
            {
                candBins[insertAt] = candBins[insertAt - 1];
                candScores[insertAt] = candScores[insertAt - 1];
                insertAt--;
            }
            candBins[insertAt] = i;
            candScores[insertAt] = score;
            candCount++;
        }

        Bucket? first = null, second = null, third = null;
        int firstBin = -1, secondBin = -1;
        for (int idx = 0; idx < candCount; idx++)
        {
            int bin = candBins[idx];
            if (first is null)
            {
                first = buckets[bin];
                firstBin = bin;
            }
            else if (second is null && CircularBinDistance(bin, firstBin, n) >= 2)
            {
                second = buckets[bin];
                secondBin = bin;
            }
            else if (third is null &&
                     CircularBinDistance(bin, firstBin, n) >= 2 &&
                     CircularBinDistance(bin, secondBin, n) >= 2)
            {
                third = buckets[bin];
                break;
            }
        }
        return (first, second, third);
    }

    private static int CircularBinDistance(int a, int b, int count)
    {
        int d = Math.Abs(a - b);
        return Math.Min(d, count - d);
    }

    private static double GetSaturation(Color c)
    {
        ToHsl(c, out _, out double sat, out _);
        return sat;
    }

    private struct Bucket
    {
        public int Count { get; private set; }
        public double Weight { get; private set; }
        private double _r, _g, _b;

        public readonly Color Average => Weight <= 0
            ? Colors.Transparent
            : Color.FromRgb(
                (byte)Math.Clamp(Math.Round(_r / Weight), 0, 255),
                (byte)Math.Clamp(Math.Round(_g / Weight), 0, 255),
                (byte)Math.Clamp(Math.Round(_b / Weight), 0, 255));

        public void Add(Color c, double w)
        {
            Count++;
            Weight += w;
            _r += c.R * w;
            _g += c.G * w;
            _b += c.B * w;
        }
    }

    private static Color Alpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Clamp(Math.Round(a.R + (b.R - a.R) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.G + (b.G - a.G) * t), 0, 255),
        (byte)Math.Clamp(Math.Round(a.B + (b.B - a.B) * t), 0, 255));

    private static void ToHsl(Color c, out double hue, out double sat, out double light)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        light = (max + min) * 0.5;
        if (d < 0.00001) { hue = sat = 0; return; }
        sat = d / (1.0 - Math.Abs(2.0 * light - 1.0));
        hue = max == r ? ((g - b) / d + (g < b ? 6 : 0)) * 60.0
            : max == g ? ((b - r) / d + 2) * 60.0
            : ((r - g) / d + 4) * 60.0;
    }

    private static Color FromHsl(double hue, double sat, double light)
    {
        hue = ((hue % 360.0) + 360.0) % 360.0;
        sat = Math.Clamp(sat, 0, 1);
        light = Math.Clamp(light, 0, 1);
        double c = (1.0 - Math.Abs(2.0 * light - 1.0)) * sat;
        double x = c * (1.0 - Math.Abs(hue / 60.0 % 2.0 - 1.0));
        double m = light - c * 0.5;
        (double r, double g, double b) = hue switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x)
        };
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round((r + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b + m) * 255.0), 0, 255));
    }
}
