using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Utils;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>SMTC 缩略图解码容错测试：确保损坏或空封面不会中断媒体快照发布。 / SMTC thumbnail decoding resilience tests.</summary>
[TestClass]
public sealed class ArtworkLoaderTests
{
    [TestMethod]
    public void DecodeThumbnailBytesReturnsNullForEmptyData()
    {
        Assert.IsNull(ArtworkLoader.DecodeThumbnailBytes([]));
    }

    [TestMethod]
    public void DecodeThumbnailBytesReturnsNullInsteadOfThrowingForCorruptPayload()
    {
        var corrupt = new byte[] { 0x00, 0x01, 0x02, 0xFF, 0xFE, 0x42, 0x43, 0x44 };
        var image = ArtworkLoader.DecodeThumbnailBytes(corrupt);
        Assert.IsNull(image);
    }

    [TestMethod]
    public void DecodeThumbnailBytesDecodesAndCachesValidPng()
    {
        var wb = new WriteableBitmap(2, 2, 96, 96, PixelFormats.Bgra32, null);
        var pixels = new byte[2 * 2 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xD0;
            pixels[i + 1] = 0x90;
            pixels[i + 2] = 0x40;
            pixels[i + 3] = 0xFF;
        }
        wb.WritePixels(new System.Windows.Int32Rect(0, 0, 2, 2), pixels, 8, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(wb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        var pngBytes = ms.ToArray();

        ArtworkLoader.ClearCache();
        var first = ArtworkLoader.DecodeThumbnailBytes(pngBytes);
        var second = ArtworkLoader.DecodeThumbnailBytes(pngBytes);

        Assert.IsNotNull(first);
        Assert.IsTrue(first.IsFrozen);
        Assert.AreSame(first, second);
    }
}
