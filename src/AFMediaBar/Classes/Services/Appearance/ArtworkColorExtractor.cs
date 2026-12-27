using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// 从专辑封面中提取具有高审美度与对比度的主题强调色。
/// Extracts an aesthetically pleasing, contrast-safe accent color from album artwork.
/// </summary>
public static class ArtworkColorExtractor
{
    /// <summary>采样边长取 48：采样开销足够小，且色相聚类仍然有意义。
    /// Sampling side of 48: cheap enough to process, yet hue clustering remains meaningful.</summary>
    private const int SampleSize = 48;

    /// <summary>饱和度下限（按主题区分）：低于该值的 accent 铺满界面后，
    /// 进度条、播控、徽章会与背景同调，交互语义随之消失。
    /// Saturation floors (per theme): below these, an accent spread across the UI
    /// makes the progress bar, playback controls and badges blend into one tone,
    /// erasing their interactive semantics.</summary>
    private const double DarkSaturationFloor = 0.45;
    private const double LightSaturationFloor = 0.40;

    /// <summary>饱和度上限：提升低饱和时防止越过阈值产生霓虹感。
    /// Saturation ceiling: keeps the low-saturation boost out of neon territory.</summary>
    private const double SaturationCeiling = 0.85;

    /// <summary>
    /// alpha 门槛：低于它的像素（含全透明）不参与取色。带 alpha 通道的封面（PNG）里透明区域的
    /// RGB 是未定义的（常为黑或残渣），读进来会聚出一类"伪主色"，让主题色被一块看不见的区域带偏。
    /// Alpha threshold: pixels below it (including fully transparent ones) are excluded. In covers with an alpha channel
    /// (PNG), transparent regions carry undefined RGB — usually black or leftover garbage — which clusters into a fake
    /// dominant color and drags the accent toward a region the user cannot even see.
    /// </summary>
    private const byte AlphaThreshold = 128;

    private sealed class CachedAccentEntry
    {
        public bool HasDark;
        public Color? DarkAccent;
        public bool HasLight;
        public Color? LightAccent;
    }

    private static readonly ConditionalWeakTable<BitmapSource, CachedAccentEntry> FrozenAccentCache = new();

    /// <summary>
    /// 从给定的图像源提取主强调色。
    /// Extracts the primary accent color from the given image source.
    /// </summary>
    /// <param name="image">封面图像源。/ The album artwork image source.</param>
    /// <param name="isDarkTheme">当前是否为深色主题（决定明度适应区间）。/ Whether the current theme is dark (determines the lightness adaptation range).</param>
    /// <returns>提取出的强调色，若图像无效或无法提取则返回 null。/ The extracted accent color, or null when the image is invalid or extraction fails.</returns>
    public static Color? ExtractAccentColor(ImageSource? image, bool isDarkTheme = true)
    {
        if (image is not BitmapSource bitmap)
            return null;

        CachedAccentEntry? cacheEntry = null;
        if (bitmap.IsFrozen)
        {
            cacheEntry = FrozenAccentCache.GetOrCreateValue(bitmap);
            lock (cacheEntry)
            {
                if (isDarkTheme && cacheEntry.HasDark)
                    return cacheEntry.DarkAccent;
                if (!isDarkTheme && cacheEntry.HasLight)
                    return cacheEntry.LightAccent;
            }
        }

        byte[]? rentedPixels = null;
        try
        {
            // 统一成 32 位便于按 4 字节步进读取；带 alpha 的源保留 Bgra32，其余转成 Bgr32。
            // Normalize to 32 bpp for 4-byte stride reads; alpha-carrying sources stay Bgra32, everything else converts to Bgr32.
            BitmapSource source = bitmap;
            bool hasAlpha = source.Format == PixelFormats.Bgra32;
            if (source.Format != PixelFormats.Bgr32 && !hasAlpha)
            {
                source = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
                hasAlpha = true;
            }

            // 缩放到固定小尺寸 SampleSize x SampleSize 进行轻量采样。/ Scale down to a fixed small SampleSize x SampleSize for lightweight sampling.
            double scaleX = (double)SampleSize / Math.Max(1, source.PixelWidth);
            double scaleY = (double)SampleSize / Math.Max(1, source.PixelHeight);
            var scaled = new TransformedBitmap(source, new ScaleTransform(scaleX, scaleY));

            int width = scaled.PixelWidth;
            int height = scaled.PixelHeight;
            int stride = width * 4;
            int byteCount = height * stride;
            rentedPixels = ArrayPool<byte>.Shared.Rent(byteCount);
            scaled.CopyPixels(rentedPixels, stride, 0);
            var pixels = rentedPixels.AsSpan(0, byteCount);

            const int binCount = 24;
            Span<ColorCandidate> buckets = stackalloc ColorCandidate[binCount];
            buckets.Clear();
            int visibleCount = 0;

            for (int i = 0; i < pixels.Length; i += 4)
            {
                // 透明与半透明像素不参与取色（见 AlphaThreshold）。/ Transparent and translucent pixels are excluded (see AlphaThreshold).
                if (hasAlpha && pixels[i + 3] < AlphaThreshold)
                    continue;

                visibleCount++;
                byte b = pixels[i];
                byte g = pixels[i + 1];
                byte r = pixels[i + 2];

                int spread = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
                if (spread < 12)
                    continue;

                // RGB 转换为 HSL。/ RGB to HSL conversion.
                RgbToHsl(r, g, b, out double h, out double s, out double l);

                // 排除死黑、死白和纯灰。/ Exclude near-black, near-white, and pure grays.
                if (l < 0.10 || l > 0.92 || s < 0.15)
                    continue;

                // 粗略量化色相（按 15 度分区，共 24 档）。/ Quantize hue coarsely (15-degree bins, 24 buckets in total).
                int hueBucket = ((int)(h / 15.0)) % binCount;
                if (hueBucket < 0) hueBucket += binCount;

                buckets[hueBucket].Add(r, g, b, s, l);
            }

            if (visibleCount == 0)
            {
                CacheAccent(cacheEntry, isDarkTheme, null);
                return null;
            }

            int minClusterPixels = Math.Max(3, (int)Math.Ceiling(visibleCount * 0.035));
            int bestIndex = -1;
            double highestScore = -1;

            for (int i = 0; i < binCount; i++)
            {
                ref readonly var center = ref buckets[i];
                if (center.Count == 0)
                    continue;

                int prev = (i + binCount - 1) % binCount;
                int next = (i + 1) % binCount;
                int clusterPixels = center.Count + buckets[prev].Count + buckets[next].Count;
                if (clusterPixels < minClusterPixels)
                    continue;

                double avgS = center.AverageSaturation;
                double avgL = center.AverageLightness;

                // 饱和度权重加成。/ Weight bonus for saturation.
                double satScore = Math.Pow(avgS, 1.3);

                // 针对深色界面的理想明度区间在 0.45 ~ 0.75 之间。/ The ideal lightness range for a dark UI lies within 0.45 ~ 0.75.
                double lightScore = 1.0 - Math.Abs(avgL - (isDarkTheme ? 0.60 : 0.40)) * 1.5;
                if (lightScore < 0.2) lightScore = 0.2;

                double score = center.Count * satScore * lightScore;
                if (score > highestScore)
                {
                    highestScore = score;
                    bestIndex = i;
                }
            }

            if (bestIndex < 0)
            {
                CacheAccent(cacheEntry, isDarkTheme, null);
                return null;
            }

            var chosen = buckets[bestIndex].GetRepresentativeColor();
            RgbToHsl(chosen.R, chosen.G, chosen.B, out double chH, out double chS, out double chL);

            // 保证在深色/浅色界面下的清晰度与可见度。/ Ensure clarity and visibility on both dark and light UIs.
            if (isDarkTheme)
            {
                if (chL < 0.42) chL = 0.52;
                if (chL > 0.85) chL = 0.75;
                if (chS < 0.40) chS = Math.Min(1.0, chS * 1.4);
            }
            else
            {
                if (chL > 0.55) chL = 0.45;
                if (chL < 0.20) chL = 0.35;
                if (chS < 0.40) chS = Math.Min(1.0, chS * 1.4);
            }

            // 饱和度下限：上面的乘法提升救不了低饱和色（s=0.28 经 ×1.4 也只到 0.39，
            // 《黑色毛衣》这类封面即如此），而低饱和 accent 铺满界面后，进度条、播控、
            // 徽章全部与背景同调、失去交互语义。因此按主题设硬下限（深色 0.45 / 浅色
            // 0.40），同时钳到 0.85 以下防霓虹。只动饱和度，色相与上面的明度钳制保持
            // 不变——这是纯色相保持的清晰度提升，不改变"像封面"的观感方向。
            // Saturation floor: the multiplicative boost above cannot rescue low-saturation
            // colors (s=0.28 only reaches 0.39 after ×1.4 — covers like "Black Sweater"),
            // and a low-saturation accent spread across the UI robs the progress bar,
            // playback controls and badges of their interactive semantics. So enforce a
            // hard per-theme floor (dark 0.45 / light 0.40) and clamp below 0.85 to avoid
            // neon. Only saturation moves; hue and the lightness clamps above stay intact —
            // a hue-preserving clarity lift that keeps the "feels like the artwork" direction.
            chS = Math.Clamp(chS, isDarkTheme ? DarkSaturationFloor : LightSaturationFloor, SaturationCeiling);

            Color extracted = AccentColorPolicy.ReadableAccent(HslToRgb(chH, chS, chL), isDarkTheme);
            CacheAccent(cacheEntry, isDarkTheme, extracted);
            return extracted;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (rentedPixels is not null)
                ArrayPool<byte>.Shared.Return(rentedPixels);
        }
    }

    private static void CacheAccent(CachedAccentEntry? entry, bool isDarkTheme, Color? value)
    {
        if (entry is null) return;
        lock (entry)
        {
            if (isDarkTheme)
            {
                entry.DarkAccent = value;
                entry.HasDark = true;
            }
            else
            {
                entry.LightAccent = value;
                entry.HasLight = true;
            }
        }
    }

    private static void RgbToHsl(byte r, byte g, byte b, out double h, out double s, out double l)
    {
        double rd = r / 255.0;
        double gd = g / 255.0;
        double bd = b / 255.0;

        double max = Math.Max(rd, Math.Max(gd, bd));
        double min = Math.Min(rd, Math.Min(gd, bd));
        double delta = max - min;

        l = (max + min) / 2.0;

        if (delta < 0.00001)
        {
            h = 0;
            s = 0;
            return;
        }

        s = l > 0.5 ? delta / (2.0 - max - min) : delta / (max + min);

        if (Math.Abs(max - rd) < 0.00001)
            h = ((gd - bd) / delta) + (gd < bd ? 6.0 : 0.0);
        else if (Math.Abs(max - gd) < 0.00001)
            h = ((bd - rd) / delta) + 2.0;
        else
            h = ((rd - gd) / delta) + 4.0;

        h *= 60.0;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        double r, g, b;

        if (s < 0.00001)
        {
            r = g = b = l;
        }
        else
        {
            double q = l < 0.5 ? l * (1.0 + s) : l + s - (l * s);
            double p = 2.0 * l - q;
            r = HueToRgb(p, q, h / 360.0 + 1.0 / 3.0);
            g = HueToRgb(p, q, h / 360.0);
            b = HueToRgb(p, q, h / 360.0 - 1.0 / 3.0);
        }

        return Color.FromRgb(
            (byte)Math.Clamp((int)Math.Round(r * 255), 0, 255),
            (byte)Math.Clamp((int)Math.Round(g * 255), 0, 255),
            (byte)Math.Clamp((int)Math.Round(b * 255), 0, 255));
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0) t += 1.0;
        if (t > 1) t -= 1.0;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 1.0 / 2.0) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }

    private struct ColorCandidate
    {
        public int Count { get; private set; }
        private long _totalR;
        private long _totalG;
        private long _totalB;
        private double _totalS;
        private double _totalL;

        public void Add(byte r, byte g, byte b, double s, double l)
        {
            Count++;
            _totalR += r;
            _totalG += g;
            _totalB += b;
            _totalS += s;
            _totalL += l;
        }

        public readonly double AverageSaturation => Count > 0 ? _totalS / Count : 0;
        public readonly double AverageLightness => Count > 0 ? _totalL / Count : 0;

        public readonly Color GetRepresentativeColor()
        {
            if (Count == 0) return Colors.Transparent;
            return Color.FromRgb(
                (byte)(_totalR / Count),
                (byte)(_totalG / Count),
                (byte)(_totalB / Count));
        }
    }
}
