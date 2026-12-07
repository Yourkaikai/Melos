using System.Buffers;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AFMediaBar.Components;

/// <summary>Sample light in floating point, then round premultiplied channels together.
/// Fine, high-frequency rounding replaces the visible ordered pattern of WPF's dark gradients.</summary>
internal sealed class SmoothGlowRaster
{
    private const int NoiseSize = 128;
    private const int ProfileSize = 4096;
    private static readonly double[] Thresholds = CreateThresholds();
    private LightSample[]? _profile;

    private readonly record struct LightSample(double Blue, double Green, double Red, double Alpha);

    internal BitmapSource Create(RadialGradientBrush gradient, Size size, Rect bounds, DpiScale dpi,
        bool dither = true, bool softFalloff = false)
    {
        int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * dpi.DpiScaleX));
        int height = Math.Max(1, (int)Math.Ceiling(bounds.Height * dpi.DpiScaleY));
        int pixelCount = width * height;
        int byteCount = pixelCount * 4;
        byte[] pixels = ArrayPool<byte>.Shared.Rent(byteCount);
        ushort[]? radii = null;
        double[]? xSquared = null;

        try
        {
            var stops = gradient.GradientStops.Select(stop => (stop.Offset, stop.Color)).OrderBy(stop => stop.Offset).ToArray();
            if (stops.Length > 0)
            {
                radii = ArrayPool<ushort>.Shared.Rent(pixelCount);
                xSquared = ArrayPool<double>.Shared.Rent(width);
                double centreX = gradient.Center.X * size.Width, centreY = gradient.Center.Y * size.Height;
                double radiusX = Math.Max(0.001, gradient.RadiusX * size.Width);
                double radiusY = Math.Max(0.001, gradient.RadiusY * size.Height);
                for (int x = 0; x < width; x++)
                {
                    double dx = (bounds.X + (x + 0.5) / dpi.DpiScaleX - centreX) / radiusX;
                    xSquared[x] = dx * dx;
                }

                for (int y = 0; y < height; y++)
                {
                    double dy = (bounds.Y + (y + 0.5) / dpi.DpiScaleY - centreY) / radiusY;
                    double ySquared = dy * dy;
                    int row = y * width;
                    for (int x = 0; x < width; x++)
                        radii[row + x] = (ushort)Math.Min(ProfileSize, Math.Round(Math.Sqrt(xSquared[x] + ySquared) * ProfileSize));
                }

                var profile = _profile ??= new LightSample[ProfileSize + 1];
                double? featherExponent = null;
                if (softFalloff && stops.Length == 3 && stops[0].Offset == 0 && stops[^1].Offset == 1 &&
                    stops[0].Color.ScA > 0 && stops[^1].Color.ScA == 0 && stops[1].Offset is > 0 and < 1)
                {
                    // Match the authored centre/midpoint, with zero slope at the centre and outer edge.
                    // A continuous light profile avoids the shoulders of piecewise-linear radial stops.
                    double radiusSquared = stops[1].Offset * stops[1].Offset;
                    double window = (1 - radiusSquared) * (1 - radiusSquared);
                    double ratio = stops[1].Color.ScA / stops[0].Color.ScA;
                    featherExponent = -Math.Log(Math.Clamp(ratio / window, 0.0001, 1)) / radiusSquared;
                }

                // 4096 radial samples keep the profile well below an 8-bit output step.
                for (int i = 0; i <= ProfileSize; i++)
                {
                    double distance = i / (double)ProfileSize;
                    int upper = 0;
                    while (upper < stops.Length - 1 && stops[upper].Offset < distance) upper++;
                    int lower = Math.Max(0, upper - 1);
                    var first = stops[lower];
                    var last = stops[upper];
                    double span = last.Offset - first.Offset;
                    double amount = span > 0 ? Math.Clamp((distance - first.Offset) / span, 0, 1) : 0;
                    double alpha = first.Color.ScA + (last.Color.ScA - first.Color.ScA) * amount;
                    if (featherExponent is { } exponent)
                    {
                        double radiusSquared = distance * distance;
                        double window = (1 - radiusSquared) * (1 - radiusSquared);
                        alpha = stops[0].Color.ScA * Math.Exp(-exponent * radiusSquared) * window;
                    }
                    double red = first.Color.R + (last.Color.R - first.Color.R) * amount;
                    double green = first.Color.G + (last.Color.G - first.Color.G) * amount;
                    double blue = first.Color.B + (last.Color.B - first.Color.B) * amount;
                    profile[i] = new LightSample(blue * alpha, green * alpha, red * alpha, 255 * alpha);
                }

                for (int y = 0; y < height; y++)
                {
                    int row = y * width;
                    int noiseRow = (y & (NoiseSize - 1)) * NoiseSize;
                    for (int x = 0; x < width; x++)
                    {
                        // A shared threshold preserves hue across the premultiplied channels.
                        double threshold = dither ? Thresholds[noiseRow + (x & (NoiseSize - 1))] : 0.5;
                        int pixel = row + x;
                        LightSample sample = profile[radii[pixel]];
                        int offset = pixel * 4;
                        pixels[offset] = Quantize(sample.Blue, threshold);
                        pixels[offset + 1] = Quantize(sample.Green, threshold);
                        pixels[offset + 2] = Quantize(sample.Red, threshold);
                        pixels[offset + 3] = Quantize(sample.Alpha, threshold);
                    }
                }
            }
            else
            {
                Array.Clear(pixels, 0, byteCount);
            }

            // BitmapSource.Create copies the staging buffer into the published bitmap before returning to the pool.
            BitmapSource result = BitmapSource.Create(width, height, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY,
                PixelFormats.Pbgra32, null, pixels, width * 4);
            result.Freeze();
            return result;
        }
        finally
        {
            if (xSquared is not null)
                ArrayPool<double>.Shared.Return(xSquared);
            if (radii is not null)
                ArrayPool<ushort>.Shared.Return(radii);
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    private static byte Quantize(double value, double threshold) =>
        (byte)Math.Clamp((int)(value + threshold), 0, 255);

    private static double[] CreateThresholds()
    {
        var white = new double[NoiseSize * NoiseSize];
        for (int i = 0; i < white.Length; i++)
        {
            uint hash = (uint)i + 0x9E3779B9u;
            hash = (hash ^ (hash >> 16)) * 0x21F0AAADu;
            hash = (hash ^ (hash >> 15)) * 0x735A2D97u;
            hash ^= hash >> 15;
            white[i] = hash / (double)uint.MaxValue;
        }
        var ranked = new (double Value, int Index)[white.Length];
        for (int y = 0; y < NoiseSize; y++)
        for (int x = 0; x < NoiseSize; x++)
        {
            int index = y * NoiseSize + x;
            double neighbours = white[y * NoiseSize + (x + 1) % NoiseSize] +
                white[y * NoiseSize + (x + NoiseSize - 1) % NoiseSize] +
                white[((y + 1) % NoiseSize) * NoiseSize + x] +
                white[((y + NoiseSize - 1) % NoiseSize) * NoiseSize + x];
            ranked[index] = (white[index] - neighbours * 0.25, index);
        }
        Array.Sort(ranked, (a, b) => a.Value.CompareTo(b.Value));
        var thresholds = new double[white.Length];
        for (int rank = 0; rank < ranked.Length; rank++) thresholds[ranked[rank].Index] = (rank + 0.5) / ranked.Length;
        return thresholds;
    }
}
