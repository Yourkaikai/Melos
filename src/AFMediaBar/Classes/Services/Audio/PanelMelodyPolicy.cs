using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>展开面板旋律舞台当前的展示形态。 / Active presentation mode of the expanded panel's melody stage.</summary>
public enum PanelMelodyStageMode
{
    Hidden = 0,
    NoLyrics = 1,
    Interlude = 2,
    Outro = 3,
    VocalLeadIn = 4
}

/// <summary>
/// 旋律舞台的 OKLCH 感知色板：直接继承专辑色域主副色相，并针对深色/浅雪花石膏表面
/// 分别保障可读对比度与真实玻璃高光极性。
/// Perceptual OKLCH melody stage palette derived from the active album color field,
/// enforcing surface contrast and true specular polarity across dark and alabaster covers.
/// </summary>
public readonly record struct MelodyStagePalette(
    bool IsLightSurface,
    Color BaseTone,
    Color MelodicTone,
    Color PeakTone,
    Color SecondaryTone,
    Color SpecularTone,
    Color HairlineTone);

/// <summary>
/// 无歌词与间奏旋律舞台的纯策略：控制出现时机（屏蔽词间短停顿）、按曲目内容自动选择 C1/C3 风格、
/// 计算音乐频段边界与主旋律频谱重心。无 UI 或时钟依赖。
/// Pure policy for the expanded panel melody stage: gates no-lyrics and genuine instrumental interludes,
/// resolves automatic track-content style selection between C1 (VelvetFilaments) and C3 (FrostedCadence),
/// builds musical frequency edges, and computes the live melodic centroid without UI or clock dependencies.
/// </summary>
public static class PanelMelodyPolicy
{
    public const int MelodyBandCount = 32;
    public const float FirstMelodyEdgeHz = 58f;
    public const float LastMelodyEdgeHz = 11500f;

    private const double MinIntroTotalSeconds = 2.6;
    private const double MinInterludeGapSeconds = 3.8;
    private const double InterludeEnterDelaySeconds = 0.45;
    private const double InterludeLeadOutSeconds = 0.70;
    private const double MinOutroSpanSeconds = 3.2;
    private const double OutroEnterDelaySeconds = 0.65;

    // The capsule stays quiet until the next actual lyric onset. The panel's visual lead-in is separate.
    internal static double ResolveCapsuleVocalHoldEnd(double sungEnd, double nextStart, double duration,
        bool startsInstrumentalSection = false)
    {
        if (double.IsFinite(nextStart))
        {
            if (!startsInstrumentalSection && nextStart - sungEnd < MinInterludeGapSeconds)
                return nextStart;
            return Math.Min(nextStart, sungEnd + InterludeEnterDelaySeconds);
        }

        return duration > 0 && duration - sungEnd < MinOutroSpanSeconds
            ? Math.Max(sungEnd, duration)
            : sungEnd + OutroEnterDelaySeconds;
    }

    private static readonly string[] CadenceMoodKeywords =
    [
        "piano", "nocturne", "clair", "waltz", "sonata", "prelude", "etude", "cello",
        "violin", "guitar", "acoustic", "jazz", "bossa", "lullaby", "ballad", "harp",
        "flute", "solo", "chamber", "quartet", "strings", "unplugged", "music box",
        "梦核", "dreamcore", "ambient", "dream", "ethereal", "lofi", "lo-fi", "chill",
        "rain", "mist", "fog", "cloud", "night", "midnight", "sleep", "drift", "vapor",
        "shoegaze", "space", "ocean", "wave", "breeze", "dusk", "twilight",
        "钢琴", "大提琴", "小提琴", "吉他", "轻音乐", "爵士", "独奏", "夜曲", "圆舞曲",
        "八音盒", "古筝", "木吉他", "弦乐", "纯钢琴", "笛",
        "氛围", "助眠", "白噪音", "晚风", "云端", "深海", "微风", "梦", "雨", "雾", "夜"
    ];

    private static readonly string[] FilamentMoodKeywords =
    [
        "ost", "soundtrack", "symphony", "orchestra", "cinematic", "epic", "electronic",
        "synth", "synthwave", "house", "techno", "beat", "post-rock", "rock", "instrumental",
        "bgm", "score", "theme", "overture", "concerto",
        "配乐", "原声", "交响", "电子", "纯音乐", "伴奏", "后摇", "主题曲"
    ];

    /// <summary>
    /// 决定当前帧应否展示旋律舞台以及是无歌词全态还是间奏淡入态。
    /// Resolves whether the melody stage should stay hidden, replace empty lyrics, or gently enter during a genuine interlude.
    /// </summary>
    public static PanelMelodyStageMode ResolveMode(
        bool isConnected,
        bool lyricsVisible,
        LyricDocument? document,
        LyricLine? currentLine,
        double position,
        double duration) => ResolveMode(isConnected, lyricsVisible, document, currentLine, position, duration, out _);

    internal static PanelMelodyStageMode ResolveMode(
        bool isConnected, bool lyricsVisible, LyricDocument? document, LyricLine? currentLine,
        double position, double duration, out (double Start, double End) interlude)
    {
        interlude = default;
        if (!isConnected || !lyricsVisible)
            return PanelMelodyStageMode.Hidden;

        if (document is not { Lines.Count: > 0 })
            return PanelMelodyStageMode.NoLyrics;

        if (!double.IsFinite(position) || position < 0)
            return PanelMelodyStageMode.Hidden;

        var lines = document.Lines;
        int boundary = LyricLineIndexPolicy.FindIndex(lines, position);
        int previousIndex = boundary, nextIndex = boundary + 1;
        while (previousIndex >= 0 && string.IsNullOrWhiteSpace(lines[previousIndex].Text)) previousIndex--;
        while (nextIndex < lines.Count && string.IsNullOrWhiteSpace(lines[nextIndex].Text)) nextIndex++;
        LyricLine? previous = previousIndex >= 0 ? lines[previousIndex] : null;
        LyricLine? next = nextIndex < lines.Count ? lines[nextIndex] : null;

        // LyricLineIndexPolicy always retains the last line with Start <= position even after it finishes singing;
        // check whether currentLine has a known sung end before deciding it is still actively being sung.
        if (currentLine is not null)
        {
            double? sungEnd = ResolveExplicitSungEnd(currentLine, next?.Start, duration);
            if (sungEnd is null || position <= sungEnd.Value)
                return PanelMelodyStageMode.Hidden;
            previous = currentLine;
        }

        // 1. Intro before the first sung line
        if (previous is null && next is not null)
        {
            if (next.Start < MinIntroTotalSeconds) return PanelMelodyStageMode.Hidden;
            interlude = (0, next.Start);
            return next.Start - position >= InterludeLeadOutSeconds
                ? PanelMelodyStageMode.Interlude : PanelMelodyStageMode.VocalLeadIn;
        }

        // 2. Instrumental interlude between two lyric lines
        if (previous is not null && next is not null)
        {
            double prevEnd = ResolveLineEnd(previous, next.Start);
            double gap = next.Start - prevEnd;
            double elapsed = position - prevEnd;
            double remaining = next.Start - position;
            if (gap < MinInterludeGapSeconds || elapsed < InterludeEnterDelaySeconds)
                return PanelMelodyStageMode.Hidden;
            interlude = (prevEnd, next.Start);
            return remaining >= InterludeLeadOutSeconds
                ? PanelMelodyStageMode.Interlude : PanelMelodyStageMode.VocalLeadIn;
        }

        // 3. Instrumental outro after the final sung line (no upcoming lyric below -> full centered framing)
        if (previous is not null)
        {
            double lastEnd = ResolveLineEnd(previous, duration > 0 ? duration : previous.Start + 4.0);
            double tailSpan = duration > 0 ? duration - lastEnd : MinOutroSpanSeconds;
            return tailSpan >= MinOutroSpanSeconds && (position - lastEnd) >= OutroEnterDelaySeconds
                ? PanelMelodyStageMode.Outro
                : PanelMelodyStageMode.Hidden;
        }

        return PanelMelodyStageMode.NoLyrics;
    }

    /// <summary>
    /// 解析生效的旋律视觉风格：手动指定时严格遵从；自动模式下按曲目名称/艺人氛围匹配 C1/C3，
    /// 无关键词时基于曲目稳定哈希均匀分配，保证同曲内绝不跳变。
    /// Resolves the concrete C1/C3 style: explicit choices win, while Auto matches track mood keywords
    /// and falls back to a stable per-track hash so styles never jitter mid-song.
    /// </summary>
    public static PanelMelodyStyle ResolveEffectiveStyle(PanelMelodyStyle configured, string? title, string? artist)
    {
        if (configured is PanelMelodyStyle.VelvetFilaments or PanelMelodyStyle.FrostedCadence)
            return configured;

        string combined = $"{title ?? string.Empty} {artist ?? string.Empty}".Trim().ToLowerInvariant();
        if (combined.Length == 0)
            return PanelMelodyStyle.VelvetFilaments;

        int cadenceScore = CountKeywordMatches(combined, CadenceMoodKeywords);
        int filamentScore = CountKeywordMatches(combined, FilamentMoodKeywords);

        if (cadenceScore > 0 || filamentScore > 0)
            return cadenceScore >= filamentScore ? PanelMelodyStyle.FrostedCadence : PanelMelodyStyle.VelvetFilaments;

        // Stable FNV-1a 32-bit hash across the 2 concrete styles for untagged tracks
        uint hash = 2166136261u;
        for (int i = 0; i < combined.Length; i++)
        {
            hash ^= combined[i];
            hash *= 16777619u;
        }

        return (hash & 1u) == 0u ? PanelMelodyStyle.VelvetFilaments : PanelMelodyStyle.FrostedCadence;
    }

    /// <summary>构建聚焦于音乐旋律频域（58 Hz–11.5 kHz）的对数频段边界。 / Builds logarithmic musical frequency edges (58 Hz–11.5 kHz).</summary>
    public static float[] CreateMelodyBandEdges(int bandCount = MelodyBandCount)
    {
        int count = Math.Clamp(bandCount, 8, 64);
        var edges = new float[count + 1];
        double ratio = Math.Pow(LastMelodyEdgeHz / (double)FirstMelodyEdgeHz, 1.0 / count);
        for (int i = 0; i <= count; i++)
            edges[i] = (float)(FirstMelodyEdgeHz * Math.Pow(ratio, i));
        edges[0] = FirstMelodyEdgeHz;
        edges[count] = LastMelodyEdgeHz;
        return edges;
    }

    /// <summary>
    /// 从实时旋律频段提取归一化主旋律重心（0..1）、整体旋律能量（0..1）与暖低频托底（0..1）。
    /// Extracts normalized melodic spectral centroid (0..1), overall melodic energy (0..1), and bass warmth (0..1).
    /// </summary>
    public static double ComputeSpectralFocus(ReadOnlySpan<float> bands, out double energy, out double bass)
    {
        energy = 0;
        bass = 0;
        if (bands.IsEmpty)
            return 0.5;

        double totalWeight = 0;
        double weightedPos = 0;
        double energySum = 0;
        double bassSum = 0;
        int bassBands = Math.Max(1, bands.Length / 5);

        for (int i = 0; i < bands.Length; i++)
        {
            double v = float.IsFinite(bands[i]) ? Math.Clamp(bands[i], 0f, 1f) : 0;
            double u = bands.Length > 1 ? i / (double)(bands.Length - 1) : 0.5;
            energySum += v;
            if (i < bassBands)
                bassSum += v;

            // Emphasize the vocal & melodic midrange (0.15..0.82) when finding the luminous focus locus
            double melodicWeight = 0.45 + 0.55 * Math.Sin(u * Math.PI);
            double w = v * v * melodicWeight;
            totalWeight += w;
            weightedPos += u * w;
        }

        energy = Math.Clamp(energySum / bands.Length * 1.45, 0, 1);
        bass = Math.Clamp(bassSum / bassBands * 1.15, 0, 1);
        return totalWeight > 0.0004 ? Math.Clamp(weightedPos / totalWeight, 0.12, 0.88) : 0.5;
    }

    /// <summary>
    /// 从当前专辑色域解析 OKLCH 感知旋律色板：
    /// - 深色封面按色相寻优最饱满显色明度（保持钴蓝宝石光、绯红丝绒金，杜绝高明度泛白），黑白封面维持纯银灰；
    /// - 浅色雪花石膏封面采用艺廊水彩蚀刻级轻对比度（2.1–2.9:1），绝不压黑抢戏，并保留柔和日光白玻璃反光。
    /// Derives a perceptual OKLCH melody palette with hue-optimal chroma on dark stages,
    /// refined watercolor-etching contrast on alabaster paper, and pure neutrality on monochrome covers.
    /// </summary>
    public static MelodyStagePalette ResolveMelodyPalette(in PanelColorFieldPolicy.ColorFieldPalette field)
    {
        var fieldMid = OklchColor.FromColor(field.FieldMid);
        var lyricSung = OklchColor.FromColor(field.LyricSung);
        var lyricPeak = OklchColor.FromColor(field.LyricPeak);
        var orb1 = OklchColor.FromColor(field.Orb1Core);
        var orb2 = OklchColor.FromColor(field.Orb2Core);
        var orb3 = OklchColor.FromColor(field.Orb3Core);

        if (field.IsLightSurface)
        {
            // Sample subtle cover pigment from Orb2/Orb3/LyricPeak/Orb1 so pale gallery paper keeps its delicate tint
            OklchColor pigment = lyricPeak;
            if (orb2.C > pigment.C) pigment = orb2;
            if (orb3.C > pigment.C) pigment = orb3;
            if (orb1.C > pigment.C) pigment = orb1;

            double chromaticity = Math.Clamp((Math.Max(pigment.C, fieldMid.C) - 0.012) / 0.058, 0.0, 1.0);
            double h1 = pigment.C >= 0.016 ? pigment.H : fieldMid.H;
            double h2 = ResolveAnalogousSecondaryHue(h1, orb3, orb2, fallbackShift: 20.0);

            // Refined architectural gallery-etching contrast anchored relative to FieldMid.L
            // (stays airy watercolor-slate on both L=0.77 warm alabaster and L=0.87 sunlit paper)
            double baseL = Math.Clamp(fieldMid.L - 0.16, 0.54, 0.72);
            double melodicL = Math.Clamp(fieldMid.L - 0.24, 0.46, 0.64);
            double peakL = Math.Clamp(fieldMid.L - 0.34, 0.36, 0.54);
            double secL = Math.Clamp(fieldMid.L - 0.19, 0.50, 0.68);

            Color baseTone = MakeTone(baseL, 0.044 * chromaticity, h1);
            Color melodicTone = EnsureContrast(MakeTone(melodicL, 0.088 * chromaticity, h1), field.FieldMid, minRatio: 2.2, darken: true);
            Color peakTone = EnsureContrast(MakeTone(peakL, 0.084 * chromaticity, h1), field.FieldMid, minRatio: 3.1, darken: true);
            Color secondaryTone = MakeTone(secL, 0.068 * chromaticity, h2);
            Color specularTone = Color.FromRgb(0xFF, 0xFE, 0xFC);
            Color hairlineTone = MakeTone(Math.Clamp(fieldMid.L - 0.22, 0.48, 0.66), 0.026 * chromaticity, h1);

            return new MelodyStagePalette(
                IsLightSurface: true,
                BaseTone: baseTone,
                MelodicTone: melodicTone,
                PeakTone: peakTone,
                SecondaryTone: secondaryTone,
                SpecularTone: specularTone,
                HairlineTone: hairlineTone);
        }
        else
        {
            double primaryC = Math.Max(lyricSung.C, fieldMid.C);
            double chromaticity = Math.Clamp((primaryC - 0.014) / 0.060, 0.0, 1.0);
            double h1 = lyricSung.C >= 0.016 ? lyricSung.H : fieldMid.H;
            double h2 = ResolveAnalogousSecondaryHue(h1, orb3, orb2, fallbackShift: 22.0);

            // Search hue-optimal lightness in [0.68..0.85] so blues stay sapphire-sky & crimsons stay rose-gold instead of bleaching white
            double bestL = 0.76, bestC = 0;
            for (int step = 0; step <= 17; step++)
            {
                double l = 0.68 + 0.01 * step;
                double c = OklchColor.MaxSrgbChroma(l, h1);
                if (c > bestC)
                {
                    bestC = c;
                    bestL = l;
                }
            }

            double baseL = Math.Clamp(bestL - 0.02, 0.71, 0.81);
            double melodicL = Math.Clamp(bestL + 0.03, 0.74, 0.86);
            double peakL = Math.Clamp(bestL + 0.13, 0.88, 0.93);
            double secL = Math.Clamp(bestL - 0.04, 0.68, 0.78);
            double peakHue = OklchColor.LerpHue(h1, h2, 0.22);

            double maxCBase = OklchColor.MaxSrgbChroma(baseL, h1);
            double maxCMelodic = OklchColor.MaxSrgbChroma(melodicL, h1);
            double maxCPeak = OklchColor.MaxSrgbChroma(peakL, peakHue);
            double maxCSec = OklchColor.MaxSrgbChroma(secL, h2);

            Color baseTone = EnsureContrast(
                MakeTone(baseL, Math.Min(0.088, maxCBase * 0.56) * chromaticity, h1),
                field.FieldMid, minRatio: 3.6, darken: false);
            Color melodicTone = EnsureContrast(
                MakeTone(melodicL, Math.Min(0.155, maxCMelodic * 0.84) * chromaticity, h1),
                field.FieldMid, minRatio: 4.6, darken: false);
            Color peakTone = EnsureContrast(
                MakeTone(peakL, Math.Min(0.082, maxCPeak * 0.64) * chromaticity, peakHue),
                field.FieldMid, minRatio: 6.2, darken: false);
            Color secondaryTone = EnsureContrast(
                MakeTone(secL, Math.Min(0.125, maxCSec * 0.72) * chromaticity, h2),
                field.FieldMid, minRatio: 3.2, darken: false);
            Color specularTone = MakeTone(0.965, Math.Min(0.032, OklchColor.MaxSrgbChroma(0.965, h1) * 0.35) * chromaticity, h1);
            Color hairlineTone = MakeTone(0.74, 0.032 * chromaticity, h1);

            return new MelodyStagePalette(
                IsLightSurface: false,
                BaseTone: baseTone,
                MelodicTone: melodicTone,
                PeakTone: peakTone,
                SecondaryTone: secondaryTone,
                SpecularTone: specularTone,
                HairlineTone: hairlineTone);
        }
    }

    /// <summary>
    /// 将 32 段音乐 FFT 严格单调无折返地映射到舞台视觉通道（完整覆盖 58 Hz–11.5 kHz，零超低频丢弃、零镜像重影）：
    /// 左侧承托暖低频与律动底盘，中段聚焦 350–1500 Hz 主旋律与人声核心，右侧顺滑展开泛音与空气感。
    /// Monotonically maps all 32 musical FFT bands (58 Hz–11.5 kHz) onto stage channels with zero fold-backs
    /// and zero dropped sub-bass, anchoring warm bass left, melodic core center, and luminous harmonics right.
    /// </summary>
    public static void MapAcousticField(
        ReadOnlySpan<float> fftBands,
        PanelMelodyStyle style,
        Span<double> destination,
        double motionStrength)
    {
        if (destination.IsEmpty)
            return;

        if (fftBands.IsEmpty || motionStrength <= 0)
        {
            destination.Clear();
            return;
        }

        double strength = Math.Clamp(motionStrength, 0.0, 1.0);
        int count = destination.Length;
        bool progressiveCadence = style == PanelMelodyStyle.FrostedCadence;

        for (int i = 0; i < count; i++)
        {
            double u = count > 1 ? i / (double)(count - 1) : 0.5;
            // Strictly monotonic C-infinity curve covering full [0, 1]:
            // C1/C2: u=0 -> 0 (58 Hz), u=0.5 -> 0.43 (~550 Hz melodic core), u=1 -> 1.0 (11.5 kHz)
            // C3: slightly denser bass/mid focus along the left editorial rail (u=0.5 -> 0.41)
            double bandU = progressiveCadence
                ? 0.65 * u + 0.35 * u * u
                : 0.72 * u + 0.28 * u * u;

            double raw = SampleBandLinear(fftBands, bandU);
            double sculpted = Math.Pow(Math.Clamp(raw, 0.0, 1.0), 1.22);
            destination[i] = sculpted * (0.48 + 0.52 * strength);
        }

        // Light 3-tap spatial coupling: keeps harmonic peaks crisp while smoothing single-bin jitter
        if (count >= 3)
        {
            double prev = destination[0];
            for (int i = 1; i < count - 1; i++)
            {
                double curr = destination[i];
                double next = destination[i + 1];
                destination[i] = prev * 0.14 + curr * 0.72 + next * 0.14;
                prev = curr;
            }
        }
    }

    /// <summary>在已映射的视觉通道上计算当前最高发光旋律重心（0.14..0.86）。 / Computes the visible melodic focus locus on mapped stage channels.</summary>
    public static double ComputeStageFocus(ReadOnlySpan<double> channels)
    {
        if (channels.IsEmpty)
            return 0.5;

        double total = 0;
        double weighted = 0;
        for (int i = 0; i < channels.Length; i++)
        {
            double v = double.IsFinite(channels[i]) ? Math.Clamp(channels[i], 0.0, 1.0) : 0.0;
            double u = channels.Length > 1 ? i / (double)(channels.Length - 1) : 0.5;
            double w = v * v;
            total += w;
            weighted += u * w;
        }

        return total > 0.0008 ? Math.Clamp(weighted / total, 0.14, 0.86) : 0.5;
    }

    private static double SampleBandLinear(ReadOnlySpan<float> src, double u)
    {
        double pos = Math.Clamp(u, 0.0, 1.0) * (src.Length - 1);
        int i0 = Math.Clamp((int)Math.Floor(pos), 0, src.Length - 1);
        int i1 = Math.Clamp(i0 + 1, 0, src.Length - 1);
        double f = pos - i0;
        double a = float.IsFinite(src[i0]) ? Math.Clamp(src[i0], 0f, 1f) : 0.0;
        double b = float.IsFinite(src[i1]) ? Math.Clamp(src[i1], 0f, 1f) : 0.0;
        return a * (1.0 - f) + b * f;
    }

    private static double ResolveAnalogousSecondaryHue(double primaryHue, OklchColor orb3, OklchColor orb2, double fallbackShift)
    {
        OklchColor? pick = null;
        if (orb3.C >= 0.018 && OklchColor.HueDistance(primaryHue, orb3.H) is >= 12.0 and <= 110.0)
            pick = orb3;
        else if (orb2.C >= 0.018 && OklchColor.HueDistance(primaryHue, orb2.H) is >= 12.0 and <= 110.0)
            pick = orb2;

        return pick is { } p
            ? OklchColor.LerpHue(primaryHue, p.H, 0.65)
            : (primaryHue + fallbackShift) % 360.0;
    }

    private static Color MakeTone(double lightness, double chroma, double hue) =>
        new OklchColor(lightness, chroma, hue).ToColor();

    private static Color EnsureContrast(Color candidate, Color surface, double minRatio, bool darken)
    {
        if (PanelArtworkPalettePolicy.ContrastRatio(candidate, surface) >= minRatio)
            return candidate;

        var ok = OklchColor.FromColor(candidate);
        for (int step = 0; step < 24; step++)
        {
            double nextL = darken ? Math.Max(0.14, ok.L - 0.025) : Math.Min(0.975, ok.L + 0.02);
            ok = ok with { L = nextL, C = Math.Min(ok.C, OklchColor.MaxSrgbChroma(nextL, ok.H) * 0.92) };
            var adjusted = ok.ToColor();
            if (PanelArtworkPalettePolicy.ContrastRatio(adjusted, surface) >= minRatio)
                return adjusted;
            if ((darken && nextL <= 0.14) || (!darken && nextL >= 0.975))
                return adjusted;
        }
        return ok.ToColor();
    }

    private static double? ResolveExplicitSungEnd(LyricLine line, double? nextStart, double duration)
    {
        if (line.Words is { Count: > 0 } words)
        {
            double lastWordEnd = words[^1].End;
            if (double.IsFinite(lastWordEnd) && lastWordEnd > line.Start)
                return lastWordEnd;
        }

        if (double.IsFinite(line.End) && line.End > line.Start)
        {
            // Explicit gap before the next sung line (e.g. QRC/YRC or timed LRC)
            if (nextStart is { } next && line.End < next - 0.35)
                return line.End;

            // Final line: explicit end before track duration, or conservative outro onset if parser filled End == duration
            if (nextStart is null)
            {
                if (duration <= 0 || line.End < duration - 0.5)
                    return line.End;
                if (duration - line.Start >= 12.0)
                    return line.Start + 6.0;
            }
        }

        return null;
    }

    private static double ResolveLineEnd(LyricLine line, double fallbackEnd)
    {
        if (line.Words is { Count: > 0 } words)
        {
            double lastWordEnd = words[^1].End;
            if (double.IsFinite(lastWordEnd) && lastWordEnd > line.Start)
                return lastWordEnd;
        }
        if (double.IsFinite(line.End) && line.End > line.Start)
        {
            if (fallbackEnd > line.Start && line.End >= fallbackEnd - 0.5 && fallbackEnd - line.Start >= 12.0)
                return line.Start + 6.0;
            return line.End;
        }
        return Math.Min(fallbackEnd, line.Start + 4.0);
    }

    private static int CountKeywordMatches(string haystack, string[] keywords)
    {
        int score = 0;
        for (int i = 0; i < keywords.Length; i++)
        {
            if (haystack.Contains(keywords[i], StringComparison.Ordinal))
                score++;
        }
        return score;
    }
}
