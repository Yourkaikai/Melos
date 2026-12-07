using System.Buffers;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Classes.Services;

/// <summary>
/// Perceptual OKLCH color representation with gamut-preserving sRGB conversion.
/// </summary>
internal readonly record struct OklchColor(double L, double C, double H)
{
    private static readonly double[] SrgbToLinearLut = CreateSrgbToLinearLut();

    internal static double SrgbByteToLinear(byte channel) => SrgbToLinearLut[channel];

    public static OklchColor FromColor(Color color)
    {
        double r = SrgbToLinearLut[color.R];
        double g = SrgbToLinearLut[color.G];
        double b = SrgbToLinearLut[color.B];

        double l = 0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b;
        double m = 0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b;
        double s = 0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b;

        double l_ = Math.Cbrt(l);
        double m_ = Math.Cbrt(m);
        double s_ = Math.Cbrt(s);

        double okL = 0.2104542553 * l_ + 0.7936177850 * m_ - 0.0040720468 * s_;
        double okA = 1.9779984951 * l_ - 2.4285922050 * m_ + 0.4505937099 * s_;
        double okB = 0.0259040371 * l_ + 0.7827717662 * m_ - 0.8086757660 * s_;

        double c = Math.Sqrt(okA * okA + okB * okB);
        double h = c < 1e-6 ? 0.0 : (Math.Atan2(okB, okA) * 180.0 / Math.PI + 360.0) % 360.0;
        return new OklchColor(Math.Clamp(okL, 0.0, 1.0), c, h);
    }

    public Color ToColor()
    {
        double l = Math.Clamp(L, 0.0, 1.0);
        double h = ((H % 360.0) + 360.0) % 360.0;
        double c = Math.Max(0.0, C);

        if (c < 1e-5)
        {
            byte gray = LinearToSrgbByte(ToLinearGray(l));
            return Color.FromRgb(gray, gray, gray);
        }

        double rad = h * Math.PI / 180.0;
        double cosH = Math.Cos(rad);
        double sinH = Math.Sin(rad);

        var (r, g, b) = ToLinearRgb(l, c * cosH, c * sinH);
        if (!IsInGamut(r, g, b))
        {
            double lo = 0.0, hi = c;
            for (int i = 0; i < 12; i++)
            {
                double mid = (lo + hi) * 0.5;
                var (mr, mg, mb) = ToLinearRgb(l, mid * cosH, mid * sinH);
                if (IsInGamut(mr, mg, mb))
                    lo = mid;
                else
                    hi = mid;
            }
            (r, g, b) = ToLinearRgb(l, lo * cosH, lo * sinH);
        }

        return Color.FromRgb(LinearToSrgbByte(r), LinearToSrgbByte(g), LinearToSrgbByte(b));
    }

    public static double MaxSrgbChroma(double l, double h)
    {
        l = Math.Clamp(l, 0.0, 1.0);
        if (l <= 0.0001 || l >= 0.9999)
            return 0.0;

        double rad = (((h % 360.0) + 360.0) % 360.0) * Math.PI / 180.0;
        double cosH = Math.Cos(rad);
        double sinH = Math.Sin(rad);

        double lo = 0.0, hi = 0.37;
        for (int i = 0; i < 12; i++)
        {
            double mid = (lo + hi) * 0.5;
            var (r, g, b) = ToLinearRgb(l, mid * cosH, mid * sinH);
            if (IsInGamut(r, g, b))
                lo = mid;
            else
                hi = mid;
        }
        return lo;
    }

    public static double HueDistance(double h1, double h2)
    {
        double d = Math.Abs(((h1 - h2) % 360.0 + 540.0) % 360.0 - 180.0);
        return d;
    }

    public static double LerpHue(double h1, double h2, double t)
    {
        double diff = ((h2 - h1) % 360.0 + 540.0) % 360.0 - 180.0;
        return ((h1 + diff * Math.Clamp(t, 0.0, 1.0)) % 360.0 + 360.0) % 360.0;
    }

    private static double ToLinearGray(double l)
    {
        double val = l;
        return val * val * val;
    }

    private static (double R, double G, double B) ToLinearRgb(double okL, double okA, double okB)
    {
        double l_ = okL + 0.3963377774 * okA + 0.2158037573 * okB;
        double m_ = okL - 0.1055613458 * okA - 0.0638541728 * okB;
        double s_ = okL - 0.0894841775 * okA - 1.2914855480 * okB;

        double l = l_ * l_ * l_;
        double m = m_ * m_ * m_;
        double s = s_ * s_ * s_;

        double r = +4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s;
        double g = -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s;
        double b = -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s;
        return (r, g, b);
    }

    private static bool IsInGamut(double r, double g, double b) =>
        r >= -1e-5 && r <= 1.0 + 1e-5 &&
        g >= -1e-5 && g <= 1.0 + 1e-5 &&
        b >= -1e-5 && b <= 1.0 + 1e-5;

    private static double[] CreateSrgbToLinearLut()
    {
        var lut = new double[256];
        for (int i = 0; i < 256; i++)
        {
            double c = i / 255.0;
            lut[i] = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return lut;
    }

    private static byte LinearToSrgbByte(double linear)
    {
        double c = Math.Clamp(linear, 0.0, 1.0);
        double srgb = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1.0 / 2.4) - 0.055;
        return (byte)Math.Clamp((int)Math.Round(srgb * 255.0), 0, 255);
    }
}

/// <summary>
/// Curated OKLCH optical curves keeping rim light, aurora, rail, and spectrum balanced across all hues.
/// </summary>
internal static class OpticalColorCurve
{
    public const double NeutralChromaThreshold = 0.014;

    private static readonly double[] HueAnchors = [15, 48, 82, 115, 152, 195, 238, 265, 305, 345];
    private static readonly double[] ChromaCeilings = [0.145, 0.132, 0.128, 0.115, 0.110, 0.096, 0.118, 0.128, 0.132, 0.142];
    private static readonly double[] DarkRimLightness = [0.715, 0.760, 0.815, 0.790, 0.765, 0.770, 0.760, 0.742, 0.748, 0.730];
    private static readonly double[] LightRimLightness = [0.500, 0.530, 0.570, 0.550, 0.520, 0.510, 0.500, 0.480, 0.490, 0.500];

    public static bool IsNeutralChroma(double c) => c < NeutralChromaThreshold;

    public static double RefineOpticalHue(double h, double lIn, double cRel)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        double shift = 0.0;

        // Gently warm harsh yellow-green/chartreuse toward champagne gold; true greens >= 125° stay untouched.
        if (h >= 92.0 && h <= 120.0)
        {
            double phase = (h - 92.0) / 28.0;
            double window = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * phase);
            shift -= 6.0 * window * Math.Clamp(cRel, 0.35, 1.0);
        }

        // Lift dark brown/terracotta toward burnished candlelight amber.
        if (h >= 45.0 && h <= 74.0 && lIn < 0.52)
        {
            double phase = (h - 45.0) / 29.0;
            double window = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * phase);
            double darkness = Math.Clamp((0.52 - lIn) / 0.25, 0.0, 1.0);
            shift += 5.0 * window * darkness;
        }

        return ((h + shift) % 360.0 + 360.0) % 360.0;
    }

    public static double OpticalChromaCeiling(double h) => SampleCyclic(h, ChromaCeilings);

    public static double OpticalRimLightness(double h, bool isDarkTheme) =>
        SampleCyclic(h, isDarkTheme ? DarkRimLightness : LightRimLightness);

    public static double MapOpticalChroma(double cIn, double cRel, double h, bool isDarkTheme)
    {
        if (cIn < NeutralChromaThreshold)
            return Math.Min(cIn * 0.35, 0.004);

        double cMax = OpticalChromaCeiling(h) * (isDarkTheme ? 1.0 : 0.96);
        double cTarget = cMax * Math.Tanh(Math.Clamp(cRel, 0.0, 1.0) * 1.45);
        double nearNeutralDamping = Math.Clamp((cIn - 0.012) / 0.018, 0.0, 1.0);
        return cIn + (cTarget - cIn) * nearNeutralDamping;
    }

    private static double SampleCyclic(double hue, double[] values)
    {
        double h = ((hue % 360.0) + 360.0) % 360.0;
        int count = HueAnchors.Length;
        for (int i = 0; i < count; i++)
        {
            double a0 = HueAnchors[i];
            int next = (i + 1) % count;
            double a1 = HueAnchors[next];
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
}

internal readonly record struct ArtworkColorSample(
    Color RawPrimary,
    Color RawSecondary,
    bool IsChromatic,
    double CoverLightness);

/// <summary>
/// Single authoritative perceptual OKLCH artwork sampler shared by capsule rim, aurora, progress rail, and spectrum.
/// </summary>
internal static class ArtworkColorSampler
{
    private const int SampleSide = 36;
    private const int BinCount = 36;

    private sealed record CachedArtworkSample(bool HasSample, ArtworkColorSample Sample);

    private static readonly ConditionalWeakTable<BitmapSource, CachedArtworkSample> FrozenCache = new();

    public static bool TrySample(ImageSource? artwork, out ArtworkColorSample sample)
    {
        sample = default;
        if (artwork is not BitmapSource bitmap || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            return false;

        bool isFrozen = bitmap.IsFrozen;
        if (isFrozen && FrozenCache.TryGetValue(bitmap, out var cached))
        {
            sample = cached.Sample;
            return cached.HasSample;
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

            Span<double> binWeights = stackalloc double[BinCount];
            Span<double> binR = stackalloc double[BinCount];
            Span<double> binG = stackalloc double[BinCount];
            Span<double> binB = stackalloc double[BinCount];
            Span<int> binPixels = stackalloc int[BinCount];
            double neutralW = 0, neutralR = 0, neutralG = 0, neutralB = 0, lightnessSum = 0;
            int visibleCount = 0;

            double halfW = Math.Max(1.0, (width - 1) / 2.0);
            double halfH = Math.Max(1.0, (height - 1) / 2.0);

            for (int y = 0; y < height; y++)
            {
                double ny = (y - halfH) / halfH;
                int rowOffset = y * stride;
                for (int x = 0; x < width; x++)
                {
                    int idx = rowOffset + x * 4;
                    byte a = pixels[idx + 3];
                    if (a < 128)
                        continue;

                    visibleCount++;
                    byte b = pixels[idx];
                    byte g = pixels[idx + 1];
                    byte r = pixels[idx + 2];

                    double nx = (x - halfW) / halfW;
                    double dist = Math.Min(1.0, Math.Sqrt(nx * nx + ny * ny) / 1.41421356);
                    double spatialWeight = 1.15 - 0.45 * dist * dist;
                    double alphaWeight = a / 255.0;
                    double totalNeutralWeight = alphaWeight * spatialWeight;

                    var ok = OklchColor.FromColor(Color.FromRgb(r, g, b));
                    neutralW += totalNeutralWeight;
                    neutralR += r * totalNeutralWeight;
                    neutralG += g * totalNeutralWeight;
                    neutralB += b * totalNeutralWeight;
                    lightnessSum += ok.L * totalNeutralWeight;

                    int max = Math.Max(r, Math.Max(g, b));
                    int min = Math.Min(r, Math.Min(g, b));
                    if (max - min < 11)
                        continue;

                    if (OpticalColorCurve.IsNeutralChroma(ok.C))
                        continue;
                    if (ok.L < 0.09 && ok.C < 0.035)
                        continue;
                    if (ok.L > 0.96 && ok.C < 0.035)
                        continue;

                    double chromaWeight = 0.18 + 0.82 * Math.Pow(Math.Min(ok.C / 0.20, 1.0), 1.1);
                    double lightnessWeight = 0.24 + 0.76 * Math.Exp(-Math.Pow((ok.L - 0.58) / 0.34, 2));
                    double w = totalNeutralWeight * chromaWeight * lightnessWeight;

                    int bin = ((int)Math.Floor(ok.H / 10.0)) % BinCount;
                    if (bin < 0) bin += BinCount;
                    binWeights[bin] += w;
                    binR[bin] += r * w;
                    binG[bin] += g * w;
                    binB[bin] += b * w;
                    binPixels[bin]++;
                }
            }

            if (visibleCount == 0)
            {
                if (isFrozen)
                    FrozenCache.AddOrUpdate(bitmap, new CachedArtworkSample(false, default));
                return false;
            }

            double coverLightness = neutralW > 0 ? Math.Clamp(lightnessSum / neutralW, 0.0, 1.0) : 0.5;
            Color neutralAvg = neutralW > 0
                ? Color.FromRgb(
                    (byte)Math.Clamp((int)Math.Round(neutralR / neutralW), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(neutralG / neutralW), 0, 255),
                    (byte)Math.Clamp((int)Math.Round(neutralB / neutralW), 0, 255))
                : Color.FromRgb(0xB8, 0xBE, 0xC6);

            Span<double> smoothed = stackalloc double[BinCount];
            for (int i = 0; i < BinCount; i++)
            {
                int prev = (i + BinCount - 1) % BinCount;
                int next = (i + 1) % BinCount;
                smoothed[i] = binWeights[i] + 0.30 * (binWeights[prev] + binWeights[next]);
            }

            int minPixels = Math.Max(3, (int)Math.Ceiling(visibleCount * 0.045));
            int primaryBin = -1;
            double primaryScore = 0;
            for (int i = 0; i < BinCount; i++)
            {
                int prev = (i + BinCount - 1) % BinCount;
                int next = (i + 1) % BinCount;
                int clusterPixels = binPixels[i] + binPixels[prev] + binPixels[next];
                if (clusterPixels < minPixels)
                    continue;

                if (smoothed[i] > primaryScore)
                {
                    primaryScore = smoothed[i];
                    primaryBin = i;
                }
            }

            if (primaryBin < 0 || primaryScore <= 0)
            {
                sample = new ArtworkColorSample(neutralAvg, neutralAvg, IsChromatic: false, coverLightness);
                if (isFrozen)
                    FrozenCache.AddOrUpdate(bitmap, new CachedArtworkSample(true, sample));
                return true;
            }

            var primaryColor = ComputeClusterColor(primaryBin, binWeights, binR, binG, binB, neutralAvg);
            int pSpread = Math.Max(primaryColor.R, Math.Max(primaryColor.G, primaryColor.B)) -
                          Math.Min(primaryColor.R, Math.Min(primaryColor.G, primaryColor.B));
            var primaryOk = OklchColor.FromColor(primaryColor);
            if (pSpread < 11 || OpticalColorCurve.IsNeutralChroma(primaryOk.C))
            {
                sample = new ArtworkColorSample(neutralAvg, neutralAvg, IsChromatic: false, coverLightness);
                if (isFrozen)
                    FrozenCache.AddOrUpdate(bitmap, new CachedArtworkSample(true, sample));
                return true;
            }

            int secondaryBin = -1;
            double secondaryScore = 0;
            for (int i = 0; i < BinCount; i++)
            {
                if (binWeights[i] <= 0)
                    continue;

                int prev = (i + BinCount - 1) % BinCount;
                int next = (i + 1) % BinCount;
                int clusterPixels = binPixels[i] + binPixels[prev] + binPixels[next];
                if (clusterPixels < minPixels)
                    continue;

                var candidate = ComputeClusterColor(i, binWeights, binR, binG, binB, neutralAvg);
                var candOk = OklchColor.FromColor(candidate);
                if (candOk.C < 0.035)
                    continue;

                double hueDist = OklchColor.HueDistance(primaryOk.H, candOk.H);
                if (hueDist < 12.0 || hueDist > 52.0)
                    continue;

                if (smoothed[i] >= primaryScore * 0.42 && smoothed[i] > secondaryScore)
                {
                    secondaryScore = smoothed[i];
                    secondaryBin = i;
                }
            }

            var secondaryColor = secondaryBin >= 0
                ? ComputeClusterColor(secondaryBin, binWeights, binR, binG, binB, neutralAvg)
                : primaryColor;
            sample = new ArtworkColorSample(primaryColor, secondaryColor, IsChromatic: true, coverLightness);
            if (isFrozen)
                FrozenCache.AddOrUpdate(bitmap, new CachedArtworkSample(true, sample));
            return true;
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            if (rentedPixels is not null)
                ArrayPool<byte>.Shared.Return(rentedPixels);
        }
    }

    private static Color ComputeClusterColor(
        int center,
        ReadOnlySpan<double> binWeights,
        ReadOnlySpan<double> binR,
        ReadOnlySpan<double> binG,
        ReadOnlySpan<double> binB,
        Color neutralAvg)
    {
        int prev = (center + BinCount - 1) % BinCount;
        int next = (center + 1) % BinCount;
        double tw = binWeights[center] + 0.35 * (binWeights[prev] + binWeights[next]);
        if (tw <= 0)
            return neutralAvg;
        double rr = binR[center] + 0.35 * (binR[prev] + binR[next]);
        double gg = binG[center] + 0.35 * (binG[prev] + binG[next]);
        double bb = binB[center] + 0.35 * (binB[prev] + binB[next]);
        return Color.FromRgb(
            (byte)Math.Clamp((int)Math.Round(rr / tw), 0, 255),
            (byte)Math.Clamp((int)Math.Round(gg / tw), 0, 255),
            (byte)Math.Clamp((int)Math.Round(bb / tw), 0, 255));
    }
}
