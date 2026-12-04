using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class ArtworkColorExtractorTests
{
    [TestMethod]
    public void ExtractAccentColor_ReturnsNullForNullImage()
    {
        var result = ArtworkColorExtractor.ExtractAccentColor(null);
        Assert.IsNull(result);
    }

    [TestMethod]
    public void ExtractAccentColor_ExtractsVibrantColorFromBitmap()
    {
        // 构造一个 64x64 的测试位图，背景为主色调 (R: 220, G: 50, B: 100 鲜艳粉红)
        int width = 64;
        int height = 64;
        int stride = width * 4;
        byte[] pixels = new byte[height * stride];

        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 100;     // B
            pixels[i + 1] = 50;  // G
            pixels[i + 2] = 220; // R
            pixels[i + 3] = 255; // A
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            stride);
        bitmap.Freeze();

        var accent = ArtworkColorExtractor.ExtractAccentColor(bitmap, isDarkTheme: true);

        Assert.IsNotNull(accent);
        // 提取的颜色应保留红色分量主导
        Assert.IsTrue(accent.Value.R > accent.Value.G);
        Assert.IsTrue(accent.Value.R > accent.Value.B);
    }

    [TestMethod]
    public void ExtractAccentColor_LowSaturationColor_RaisesToDarkThemeFloor()
    {
        // 低饱和纯色 HSL(200°, s≈0.25, l=0.5) = RGB(96, 138, 159)：
        // s=0.247 高于采样门槛 0.15、l=0.5 在入选区间内，因此仍能成为代表色；
        // 但乘法提升（×1.4）只能到 ~0.35，必须由饱和度下限抬到深色主题的 0.45。
        // Low-saturation solid HSL(200°, s≈0.25, l=0.5) = RGB(96, 138, 159):
        // s=0.247 clears the 0.15 sampling gate and l=0.5 is within range, so it
        // still becomes the representative color; the ×1.4 boost only reaches ~0.35,
        // so the dark-theme floor (0.45) must lift it.
        var bitmap = CreateSolidBitmap(96, 138, 159);
        var accent = ArtworkColorExtractor.ExtractAccentColor(bitmap, isDarkTheme: true);

        Assert.IsNotNull(accent);
        RgbToHsl(accent.Value.R, accent.Value.G, accent.Value.B, out _, out double saturation, out _);

        // 按测试内自算的 HSL 断言，而非硬编码期望 RGB：
        // 结果经 HSL→RGB→byte 量化往返，在 HSL 层断言对舍入更稳健。
        // Assert on self-computed HSL instead of a hardcoded expected RGB:
        // the result round-trips through HSL→RGB→byte quantization, so the HSL
        // level is the robust place to assert.
        // 8-bit RGB 量化会吃掉小数：0.45 回算可能落到 ~0.44，断言留一个量化台阶的容差。
        // 8-bit RGB quantisation eats a fraction: 0.45 can round-trip to ~0.44, so allow one quantisation step.
        Assert.IsTrue(saturation >= 0.44, $"Expected saturation >= 0.44 (dark floor 0.45 minus quantisation), got {saturation:F4}.");
    }

    [TestMethod]
    public void ExtractAccentColor_LowSaturationColor_RaisesToLightThemeFloor()
    {
        // 对称断言：同一低饱和纯色在浅色主题下应被抬到 0.40 的下限。
        // Symmetric check: the same low-saturation solid must reach the
        // light-theme floor of 0.40.
        var bitmap = CreateSolidBitmap(96, 138, 159);
        var accent = ArtworkColorExtractor.ExtractAccentColor(bitmap, isDarkTheme: false);

        Assert.IsNotNull(accent);
        RgbToHsl(accent.Value.R, accent.Value.G, accent.Value.B, out _, out double saturation, out _);

        Assert.IsTrue(saturation >= 0.39, $"Expected saturation >= 0.39 (light floor 0.40 minus quantisation), got {saturation:F4}.");
    }

    [TestMethod]
    public void ExtractAccentColor_MonochromeWithMinorJpegNoise_ReturnsNull()
    {
        const int width = 48;
        const int height = 48;
        var pixels = new byte[height * width * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                // 98% neutral gray, ~2% slightly warm artifact pixels (below 3.5% cluster threshold)
                if (x < 6 && y < 7)
                {
                    pixels[i] = 90;      // B
                    pixels[i + 1] = 110; // G
                    pixels[i + 2] = 155; // R
                    pixels[i + 3] = 255;
                }
                else
                {
                    pixels[i] = 110;
                    pixels[i + 1] = 110;
                    pixels[i + 2] = 110;
                    pixels[i + 3] = 255;
                }
            }
        }

        var accent = ArtworkColorExtractor.ExtractAccentColor(
            BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4),
            isDarkTheme: true);
        Assert.IsNull(accent);
    }

    /// <summary>构造 64x64 Bgra32 纯色位图，构造法与上方 vibrant 测试保持一致。
    /// Builds a 64x64 solid-color Bgra32 bitmap, matching the vibrant test's approach.</summary>
    private static BitmapSource CreateSolidBitmap(byte r, byte g, byte b)
    {
        int width = 64;
        int height = 64;
        int stride = width * 4;
        byte[] pixels = new byte[height * stride];

        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255; // A
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    // 测试内自算 HSL（与被测代码同一算法），使断言落在饱和度而非具体 RGB 值上。
    // Self-computed HSL (same math as the production code) so assertions target
    // saturation rather than specific RGB values.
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
}

[TestClass]
public sealed class ArtworkColorExtractorAlphaTests
{
    private static BitmapSource CreateBgra32(int width, int height, byte[] pixels)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    [TestMethod]
    public void ExtractAccentColor_TransparentRegionDoesNotProduceAccent()
    {
        // 左半全透明（RGB 残渣是鲜艳红——修复前它会聚出伪主色），右半不透明纯蓝：
        // 期望主色是蓝系，且红色的 RGB 残渣完全不出现在结果里。
        // The left half is fully transparent (its RGB leftovers are vivid red — before the fix they clustered into a fake
        // accent), the right half is opaque pure blue: the accent must be blue-ish with no trace of the red leftovers.
        const int width = 64;
        const int height = 64;
        var pixels = new byte[height * width * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var offset = (y * width + x) * 4;
                if (x < width / 2)
                {
                    pixels[offset] = 60;      // B（透明区残渣）
                    pixels[offset + 1] = 40;  // G
                    pixels[offset + 2] = 230; // R（鲜艳红）
                    pixels[offset + 3] = 0;   // A = 0 全透明
                }
                else
                {
                    pixels[offset] = 235;     // B
                    pixels[offset + 1] = 80;  // G
                    pixels[offset + 2] = 30;  // R
                    pixels[offset + 3] = 255; // A 不透明
                }
            }
        }

        var accent = ArtworkColorExtractor.ExtractAccentColor(CreateBgra32(width, height, pixels), isDarkTheme: true);

        Assert.IsNotNull(accent);
        Assert.IsTrue(accent.Value.B > accent.Value.R, $"blue must dominate, got {accent}");
        Assert.IsTrue(accent.Value.B > accent.Value.G, $"blue must dominate, got {accent}");
    }

    [TestMethod]
    public void ExtractAccentColor_FullyTransparentImageYieldsNull()
    {
        const int width = 32;
        const int height = 32;
        var pixels = new byte[height * width * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 200;
            pixels[i + 1] = 60;
            pixels[i + 2] = 60;
            // A 保持 0：整张图都不可见。/ Alpha stays 0: nothing in the image is visible.
        }

        var accent = ArtworkColorExtractor.ExtractAccentColor(CreateBgra32(width, height, pixels), isDarkTheme: true);

        Assert.IsNull(accent);
    }
}
