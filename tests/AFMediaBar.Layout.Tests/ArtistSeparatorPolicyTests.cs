using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 艺术家分隔符切分规则的测试。这条规则同时喂给歌词搜索的降级清洗与 QQ 音乐红心的曲目识别，
/// 切错了两边一起错，所以多字符、字面量、大小写与空表回退都要钉死。
/// Tests for the artist-separator split rules. The same rules feed lyric-search cleaning and the QQ Music heart's track
/// matching — a wrong split breaks both, so multi-character separators, literal matching, casing, and the empty-list fallback
/// are all pinned here.
/// </summary>
[TestClass]
public sealed class ArtistSeparatorPolicyTests
{
    [TestMethod]
    public void Split_MultiCharacterSeparator()
    {
        var segments = ArtistSeparatorPolicy.Split("A feat. B", ["feat."]);
        CollectionAssert.AreEqual(new[] { "A", "B" }, segments);
        Assert.AreEqual("A", ArtistSeparatorPolicy.PrimaryArtist("A feat. B", ["feat."]));
    }

    [TestMethod]
    public void Split_RoundRobinOverAllSeparators()
    {
        var segments = ArtistSeparatorPolicy.Split("A & B、C/D", ["&", "、", "/"]);
        CollectionAssert.AreEqual(new[] { "A", "B", "C", "D" }, segments);
    }

    [TestMethod]
    public void Split_SeparatorIsLiteralNotRegex()
    {
        // "." 在正则里匹配任意字符；作为分隔符必须按字面生效，"AxB" 不能被 "a.b" 家族误伤。
        // "." matches anything in a regex; as a separator it must work literally, and "AxB" must not be torn by a "."-family rule.
        var segments = ArtistSeparatorPolicy.Split("AxB", ["."]);
        CollectionAssert.AreEqual(new[] { "AxB" }, segments);
        Assert.AreEqual("A feat B", ArtistSeparatorPolicy.PrimaryArtist("A feat B", ["feat."]));
    }

    [TestMethod]
    public void Split_IsCaseSensitiveOrdinal()
    {
        // 刻意保守：大小写不敏感会让手输的 "FEAT." 吞掉所有含 feat 的内容之外的东西不可控；
        // 精确匹配下打错的分隔符只是"不生效"，用户立刻能看见并修正。
        // Deliberately conservative: case-insensitive matching would make a mistyped "FEAT." unpredictable, while exact
        // matching turns a wrong separator into a visible no-op the user can fix immediately.
        var segments = ArtistSeparatorPolicy.Split("A Feat. B", ["feat."]);
        CollectionAssert.AreEqual(new[] { "A Feat. B" }, segments);
    }

    [TestMethod]
    public void Split_SpaceSeparatorIsAllowed()
    {
        // 上游同款能力：允许空格分隔符（用户的自由，代价自负——"Trent Dabbs" 会被切成两段）。
        // The upstream capability: a space separator is allowed (the user's call, at their own cost — "Trent Dabbs" splits).
        var segments = ArtistSeparatorPolicy.Split("Trent Dabbs", [" "]);
        CollectionAssert.AreEqual(new[] { "Trent", "Dabbs" }, segments);
    }

    [TestMethod]
    public void Split_NullOrEmptySeparators_ReturnsWholeValue()
    {
        CollectionAssert.AreEqual(new[] { "A feat. B" }, ArtistSeparatorPolicy.Split("A feat. B", null));
        CollectionAssert.AreEqual(new[] { "A feat. B" }, ArtistSeparatorPolicy.Split("A feat. B", []));
        CollectionAssert.AreEqual(new[] { "A feat. B" }, ArtistSeparatorPolicy.Split("A feat. B", ["", "  "]));
    }

    [TestMethod]
    public void Split_NullAndWhitespaceValue_YieldsEmpty()
    {
        Assert.AreEqual(0, ArtistSeparatorPolicy.Split(null, ["/"]).Length);
        Assert.AreEqual(0, ArtistSeparatorPolicy.Split("   ", ["/"]).Length);
        Assert.AreEqual(string.Empty, ArtistSeparatorPolicy.PrimaryArtist(null, ["/"]));
    }

    [TestMethod]
    public void Settings_EmptyListNormalizesBackToDefault()
    {
        var normalized = new ArtistSeparatorSettings([]).Normalize();
        CollectionAssert.AreEqual(ArtistSeparatorSettings.Default.Separators!.ToArray(), normalized.Separators!.ToArray());

        // 删光分隔符 = 回到升级前行为，而不是"没有分隔符"——两种语义在界面上无法区分，默认行为更安全。
        // Deleting every separator returns to the pre-feature behaviour rather than "no separators" — the two are
        // indistinguishable in the interface, and the default is the safer of the two.
        var kept = new ArtistSeparatorSettings([" feat. ", "feat.", "", "/"]).Normalize();
        CollectionAssert.AreEqual(new[] { "feat.", "/" }, kept.Separators!.ToArray());
    }
}
