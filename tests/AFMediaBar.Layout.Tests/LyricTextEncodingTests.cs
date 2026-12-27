using AFMediaBar.Classes.Services.Lyrics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Text;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class LyricTextEncodingTests
{
    [TestMethod]
    public void Bug528_JeVeuxCatalogDamageAndSecondaryTextAreRepairedBeforePresentation()
    {
        var doc = LyricsTextParser.Parse(
            "[00:01.00]cÅ\"ur Ã Paris\n[00:02.00]dÃ©couvrir ma libertÃ©\n[00:03.00]ici et lÃ\n[00:04.00]fin",
            "[00:01.00]心 · cÅ“ur", "[00:01.00]dÃ©jÃ\u00a0", filterInfoLines: false);
        Assert.AreEqual("cœur à Paris", doc.Lines[0].Text);
        Assert.AreEqual("découvrir ma liberté", doc.Lines[1].Text);
        Assert.AreEqual("ici et là", doc.Lines[2].Text);
        Assert.AreEqual("心 · cœur", doc.Lines[0].Translation);
        Assert.AreEqual("déjà", doc.Lines[0].Romanization);
        Assert.AreEqual(2d, doc.Lines[1].Start);
    }

    [TestMethod]
    public void Bug528_Utf8ReadAsLatin1OrWindows1252AndMixedScripts()
    {
        foreach (var text in new[] { "cœur déjà", "冬の花（冬之花）", "안녕하세요", "Привет", "مرحبا", "🌙 · música" })
        {
            string damaged = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text));
            Assert.AreEqual("夜 " + text + " ♫", LyricTextEncoding.Repair("夜 " + damaged + " ♫"));
        }
        Assert.AreEqual("l’été", LyricTextEncoding.Repair("lâ€™Ã©tÃ©"));
        Assert.AreEqual("été", LyricTextEncoding.Repair("ÃƒÂ©tÃƒÂ©"));
        Assert.AreEqual("cœur", LyricTextEncoding.Repair("cÅ\u0093ur"));
        Assert.AreEqual("déjà", LyricTextEncoding.DecodePlain("dÃ&#169;jÃ&#160;"));
    }

    [TestMethod]
    public void Bug528_CorrectTextAndAmbiguousFragmentsAreNotRewritten()
    {
        foreach (var text in new[] { "Ångström · SÃO PAULO · déjà · cœur", "AMANHÃ\u00a0É", "Ö… “café…”", "Noël, liberté !",
            "…冬の花 · 가을 · Катюша · مرحبا", "“à” & R&B", "Ã", "Â", "Å", "Ãx", "Ã a", "lÃ", "a�b", "e\u0301" })
        {
            Assert.AreSame(text, LyricTextEncoding.Repair(text), text);
        }
    }

    [TestMethod]
    public void Bug528_OneLetterSplitAcrossTimestampsKeepsOuterBoundaries()
    {
        var doc = LyricsTextParser.Parse(
            "[1000,2000](1000,500,0)Ã(1500,500,0)©(2000,1000,0)té\n[5000,900](5000,900,0)end",
            filterInfoLines: false);
        var line = doc.Lines[0];
        Assert.AreEqual("été", line.Text);
        Assert.AreEqual(line.Text, string.Concat(line.Words.Select(w => w.Text)));
        Assert.AreEqual(1d, line.Words[0].Start);
        Assert.AreEqual(2d, line.Words[0].End);
        Assert.AreEqual(2d, line.Words[1].Start);
    }

    [TestMethod]
    public void Bug528_SyllableTextAgreesWithFullLineAndClockAfterRepair()
    {
        var doc = LyricsTextParser.Parse(
            "[1000,2000](1000,500,0)cÅ“ur(1500,500,0)&amp;(2000,1000,0)Ã©tÃ©\n[5000,900](5000,900,0)end",
            filterInfoLines: false);
        var line = doc.Lines[0];
        Assert.AreEqual("cœur&été", line.Text);
        Assert.AreEqual(line.Text, string.Concat(line.Words.Select(w => w.Text)));
        Assert.AreEqual(1.5, line.Words[1].Start);
        Assert.AreEqual(3d, line.Words[2].End);
    }

    [TestMethod]
    public void Bug1246_PreserveAccentedPunctuationAndDecodeEachLegacyField()
    {
        foreach (var text in new[] { "«LIBERTÉ»", "«Â»", "café»…", "Å…", "Ä”", "Ã’" })
            Assert.AreEqual(text, LyricTextEncoding.Repair(text));
        const string line = "[00:01]样本";
        Assert.AreEqual(line, QQMusicLyricsProvider.DecodeLegacyField(Convert.ToBase64String(Encoding.UTF8.GetBytes(line))));
        Assert.AreEqual(line, QQMusicLyricsProvider.DecodeLegacyField(line));
    }
}
