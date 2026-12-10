using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public class SettingsSearchQueryTests
{
    [DataTestMethod]
    [DataRow("歌词 网易云")]
    [DataRow("网易云　歌词")]
    [DataRow("歌词　　ＬＲＣＬＩＢ")]
    public void MixedKeywordsReachTheCorrectLyricsSourcesGroup(string query)
    {
        var hits = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries);
        Assert.IsTrue(hits.Count > 0, $"No hit for {query}.");
        Assert.AreEqual(SettingsPageKey.Lyrics, hits[0].Page);
        Assert.AreEqual(2, hits[0].GroupIndex);
    }

    [DataTestMethod]
    [DataRow("歌词 字号")]
    [DataRow("歌詞　字號")]
    [DataRow("lyrics font size")]
    public void LyricsFontSizeSearchTargetsTheActualAppearanceControl(string query)
    {
        var hits = SettingsSearchPolicy.Search(query, SettingsSearchIndex.Entries);
        Assert.IsTrue(hits.Count > 0, $"No hit for {query}.");
        Assert.AreEqual(SettingsPageKey.Appearance, hits[0].Page);
        Assert.AreEqual(1, hits[0].GroupIndex);
    }

    [TestMethod]
    public void FullWidthAsciiUsesTheExistingSearchRanking()
    {
        var original = SettingsSearchPolicy.Search("LRCLIB", SettingsSearchIndex.Entries);
        Assert.IsTrue(original.Count > 0);
        CollectionAssert.AreEqual(original.ToArray(),
            SettingsSearchPolicy.Search("ＬＲＣＬＩＢ", SettingsSearchIndex.Entries).ToArray());
    }

    [TestMethod]
    public void FallbackRequiresEveryTermOnTheSameGroupAndKeepsExactAhead()
    {
        SettingsSearchEntry[] entries =
        [
            new(SettingsPageKey.DisplayModes, 2, "Taskbar", "Only one", "", ["font"]),
            new(SettingsPageKey.Appearance, 1, "Appearance", "Text", "", ["font", "size"]),
            new(SettingsPageKey.Lyrics, 0, "Lyrics", "Font size", "", [])
        ];

        Assert.AreEqual(SettingsPageKey.Lyrics, SettingsSearchPolicy.Search("font size", entries)[0].Page);
        var fallback = SettingsSearchPolicy.Search("size font", entries);
        Assert.AreEqual(SettingsPageKey.Lyrics, fallback[0].Page);
        Assert.IsFalse(fallback.Any(hit => hit.Page == SettingsPageKey.DisplayModes));
        Assert.AreEqual(0, SettingsSearchPolicy.Search("size font unindexed", entries).Count);
        Assert.AreEqual(0, SettingsSearchPolicy.Search("　   ", entries).Count);
    }
}
