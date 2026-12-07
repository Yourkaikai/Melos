using System.Buffers;
using System.Windows.Media;

namespace AFMediaBar.Classes.Utils;

/// <summary>
/// 根据 BGRA 像素数据计算封面主色，不依赖缓存、网络或应用资源。
/// Calculates artwork dominant colors from BGRA pixels without cache, network, or application-resource dependencies.
/// </summary>
public static class DominantColorCalculator
{
    private readonly record struct RgbSample(byte R, byte G, byte B);

    private static readonly double[] Linear22Lut = CreateLinear22Lut();

    /// <summary>
    /// 计算给定 BGRA 像素缓冲区的主色。
    /// Calculates dominant colors for the supplied BGRA pixel buffer.
    /// </summary>
    /// <param name="pixels">按行连续排列的 BGRA32 像素数据。/ Row-major BGRA32 pixel data.</param>
    /// <param name="width">像素宽度。/ Pixel width.</param>
    /// <param name="height">像素高度。/ Pixel height.</param>
    /// <param name="colorCount">需要的颜色数量。/ Number of colors requested.</param>
    /// <param name="maxIterations">K-means 最大迭代次数。/ Maximum K-means iterations.</param>
    /// <param name="darkTheme">是否按深色主题提升暗色并降低饱和度。/ Whether to lift dark colors and reduce saturation for dark theme.</param>
    /// <returns>计算出的不透明颜色；输入无效时返回空集合。单色模式没有有效样本时保留历史直方图回退色。/ Opaque colors, or an empty collection for invalid input. Single-color mode preserves the historical histogram fallback when no valid sample exists.</returns>
    public static IReadOnlyList<Color> Calculate(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int colorCount,
        int maxIterations = 15,
        bool darkTheme = false)
    {
        if (width <= 0 || height <= 0 || colorCount <= 0 || maxIterations < 0 ||
            pixels.Length < (long)width * height * 4)
        {
            return [];
        }

        var pixelCount = checked(width * height);
        var rng = Random.Shared;
        // Small test-sized images need all samples; normal artwork keeps the historical ~10% sampling cost.
        var sampleAllPixels = pixelCount <= 100;
        var estimatedCapacity = sampleAllPixels ? pixelCount : Math.Max(16, pixelCount / 9);
        var samples = new List<RgbSample>(estimatedCapacity);
        for (var pixelIndex = 0; pixelIndex < pixelCount; pixelIndex++)
        {
            var offset = pixelIndex * 4;
            var b = pixels[offset];
            var g = pixels[offset + 1];
            var r = pixels[offset + 2];
            var a = pixels[offset + 3];

            if (a < 128 || (!sampleAllPixels && rng.Next(10) != 0))
            {
                continue;
            }

            samples.Add(new RgbSample(r, g, b));
        }

        // The former inline histogram returned the center of bin zero when no opaque/sampled
        // pixel existed. Preserve that single-color fallback while multi-color mode stays empty.
        if (samples.Count == 0 && colorCount > 1)
        {
            return [];
        }

        if (colorCount == 1)
        {
            return [AdjustForTheme(FindHistogramPeak(samples), darkTheme)];
        }

        var clusterCount = Math.Min(colorCount, samples.Count);
        var centroidR = new double[clusterCount];
        var centroidG = new double[clusterCount];
        var centroidB = new double[clusterCount];

        // Partial Fisher-Yates selection of distinct initial centroids without LINQ/OrderBy allocation.
        var sampleCount = samples.Count;
        var rentedIndices = ArrayPool<int>.Shared.Rent(sampleCount);
        try
        {
            for (var i = 0; i < sampleCount; i++)
                rentedIndices[i] = i;

            for (var i = 0; i < clusterCount; i++)
            {
                int pick = rng.Next(i, sampleCount);
                (rentedIndices[i], rentedIndices[pick]) = (rentedIndices[pick], rentedIndices[i]);
                var chosen = samples[rentedIndices[i]];
                centroidR[i] = chosen.R;
                centroidG[i] = chosen.G;
                centroidB[i] = chosen.B;
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(rentedIndices);
        }

        var sumR = new double[clusterCount];
        var sumG = new double[clusterCount];
        var sumB = new double[clusterCount];
        var counts = new int[clusterCount];

        for (var iteration = 0; iteration < maxIterations; iteration++)
        {
            Array.Clear(sumR);
            Array.Clear(sumG);
            Array.Clear(sumB);
            Array.Clear(counts);

            for (var s = 0; s < sampleCount; s++)
            {
                var pixel = samples[s];
                var best = 0;
                var bestDistance = double.MaxValue;
                for (var index = 0; index < clusterCount; index++)
                {
                    var dr = pixel.R - centroidR[index];
                    var dg = pixel.G - centroidG[index];
                    var db = pixel.B - centroidB[index];
                    var distance = dr * dr + dg * dg + db * db;
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        best = index;
                    }
                }

                sumR[best] += pixel.R;
                sumG[best] += pixel.G;
                sumB[best] += pixel.B;
                counts[best]++;
            }

            var converged = true;
            for (var index = 0; index < clusterCount; index++)
            {
                int count = counts[index];
                if (count == 0)
                {
                    continue;
                }

                var newR = sumR[index] / count;
                var newG = sumG[index] / count;
                var newB = sumB[index] / count;
                var dr = newR - centroidR[index];
                var dg = newG - centroidG[index];
                var db = newB - centroidB[index];
                if (dr * dr + dg * dg + db * db > 1.0)
                {
                    converged = false;
                }

                centroidR[index] = newR;
                centroidG[index] = newG;
                centroidB[index] = newB;
            }

            if (converged)
            {
                break;
            }
        }

        var output = new Color[clusterCount];
        for (var i = 0; i < clusterCount; i++)
        {
            var raw = Color.FromArgb(255, (byte)centroidR[i], (byte)centroidG[i], (byte)centroidB[i]);
            output[i] = AdjustForTheme(raw, darkTheme);
        }

        return output;
    }

    private static Color FindHistogramPeak(List<RgbSample> samples)
    {
        const int quantBits = 4;
        const int bins = 1 << quantBits;
        const int histogramLength = bins * bins * bins;
        var histogram = ArrayPool<int>.Shared.Rent(histogramLength);
        Array.Clear(histogram, 0, histogramLength);
        try
        {
            for (var i = 0; i < samples.Count; i++)
            {
                var pixel = samples[i];
                var r = pixel.R / 255f;
                var g = pixel.G / 255f;
                var b = pixel.B / 255f;
                var max = MathF.Max(r, MathF.Max(g, b));
                var min = MathF.Min(r, MathF.Min(g, b));
                var chroma = max - min;
                var lightness = (max + min) / 2f;
                if (chroma < 0.15f || lightness < 0.15f || lightness > 0.85f)
                {
                    continue;
                }

                var weight = chroma * chroma;
                var ri = pixel.R >> (8 - quantBits);
                var gi = pixel.G >> (8 - quantBits);
                var bi = pixel.B >> (8 - quantBits);
                histogram[ri * bins * bins + gi * bins + bi] += (int)(weight * 100);
            }

            var peakIndex = 0;
            for (var index = 1; index < histogramLength; index++)
            {
                if (histogram[index] > histogram[peakIndex])
                {
                    peakIndex = index;
                }
            }

            var peakR = peakIndex / (bins * bins);
            var peakG = (peakIndex / bins) % bins;
            var peakB = peakIndex % bins;
            var halfBin = 1 << (8 - quantBits - 1);
            return Color.FromArgb(
                255,
                (byte)((peakR << (8 - quantBits)) + halfBin),
                (byte)((peakG << (8 - quantBits)) + halfBin),
                (byte)((peakB << (8 - quantBits)) + halfBin));
        }
        finally
        {
            ArrayPool<int>.Shared.Return(histogram);
        }
    }

    private static Color AdjustForTheme(Color color, bool darkTheme)
    {
        var r = Linear22Lut[color.R];
        var g = Linear22Lut[color.G];
        var b = Linear22Lut[color.B];
        if (darkTheme)
        {
            var luminance = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            var targetLuminance = Math.Max(luminance, 0.75);
            var scale = targetLuminance / Math.Max(0.0001, luminance);
            r *= scale;
            g *= scale;
            b *= scale;
        }

        const double desaturation = 0.35;
        var newLuminance = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        r += (newLuminance - r) * desaturation;
        g += (newLuminance - g) * desaturation;
        b += (newLuminance - b) * desaturation;
        return Color.FromArgb(color.A, ToGamma(r), ToGamma(g), ToGamma(b));
    }

    private static double[] CreateLinear22Lut()
    {
        var lut = new double[256];
        for (int i = 0; i < 256; i++)
            lut[i] = Math.Pow(i / 255.0, 2.2);
        return lut;
    }

    private static byte ToGamma(double value) =>
        (byte)Math.Clamp(Math.Pow(value, 1.0 / 2.2) * 255.0, 0, 255);
}
