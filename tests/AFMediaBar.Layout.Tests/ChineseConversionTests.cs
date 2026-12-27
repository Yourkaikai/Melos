using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Adapter = Microsoft.International.Converters.TraditionalChineseToSimplifiedConverter.ChineseConverter;
using Direction = Microsoft.International.Converters.TraditionalChineseToSimplifiedConverter.ChineseConversionDirection;
using Lyrics = Lyricify.Lyrics.Helpers.General.ChineseConverter;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class ChineseConversionTests
{
    [TestMethod]
    public void Bug954_LyricsUseOurWindowsAdapterInBothDirections()
    {
        Assert.AreEqual("Melos Windows Chinese conversion adapter",
            typeof(Adapter).Assembly.GetCustomAttribute<AssemblyProductAttribute>()!.Product);
        const string simple = "音乐与星空 · Test 🎵";
        const string traditional = "音樂與星空 · Test 🎵";
        Assert.AreEqual(simple, Lyrics.ConvertToSimplifiedChinese(traditional));
        Assert.AreEqual(traditional, Lyrics.ConvertToTraditionalChinese(simple));
        Assert.AreEqual("风\0云", Adapter.Convert("風\0雲", Direction.TraditionalToSimplified));
        Assert.AreEqual("", Adapter.Convert("", Direction.SimplifiedToTraditional));
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => Adapter.Convert("乐", (Direction)2));
    }
}
