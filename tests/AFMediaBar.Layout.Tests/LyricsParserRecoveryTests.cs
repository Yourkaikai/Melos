using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services.Lyrics;
using Lyricify.Lyrics.Models;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class LyricsParserRecoveryTests
{
    [DataTestMethod]
    [DataRow("10.00", "10.05")]
    [DataRow("10.05", "10.00")]
    [DataRow("10.00", "09.99")]
    public void Bug1004_DuetSlotsAreMatchedOnlyOnceInBothDirections(string main, string second)
    {
        var lines = LyricsTextParser.Parse($"[00:10.00]A\n[00:{main}]B",
            $"[00:10.00]甲\n[00:{second}]乙", filterInfoLines: false).Lines;
        Assert.AreEqual(2, lines.Count);
        CollectionAssert.AreEquivalent(new[] { "甲", "乙" }, lines.Select(line => line.Translation).ToArray());
    }

    [TestMethod]
    public void Bug1004_IndependentCreditsCannotOverrideSungTextOrCloserFallback()
    {
        var lines = LyricsTextParser.Parse("[00:00.30]Alpha\n[00:05.00]Beta",
            "[00:00.00]作词 : Example\n[00:05.30]Old", "[00:00.00]作曲 : Example\n[00:05.00]B", null, 7, true,
            "[00:00.30]First\n[00:05.00]Second", null).Lines;
        Assert.AreEqual("First", lines[0].Translation);
        Assert.IsNull(lines[0].Romanization);
        Assert.AreEqual("Second", lines[1].Translation);
        Assert.AreEqual("B", lines[1].Romanization);
    }

    [TestMethod]
    public void Bug1005_InheritOffsetOnlyIfIndependentAlignmentImproves()
    {
        var lines = LyricsTextParser.Parse("[offset:1000]\n[00:03.00]A\n[00:04.00]B\n[00:05.00]C",
            "[00:03.00]甲\n[00:04.00]乙\n[00:05.00]丙",
            "[00:02.00]a\n[00:03.00]b\n[00:04.00]c", filterInfoLines: false).Lines;
        CollectionAssert.AreEqual(new[] { "甲", "乙", "丙" }, lines.Select(x => x.Translation).ToArray());
        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, lines.Select(x => x.Romanization).ToArray());
        Assert.AreEqual(2d, lines[0].Start);
        Assert.IsNull(LyricsTextParser.Parse("[offset:1000]\n[00:03.00]A",
            "[offset:0]\n[00:03.00]B", filterInfoLines: false).Lines[0].Translation);
    }

    [TestMethod]
    public void Bug1006_CompanionRowsDoNotEndTheLastWordAndFinalWordsUseDuration()
    {
        var lines = LyricsTextParser.Parse(
            "[00:10.00]<00:10.00>One<00:10.50>Two\n[00:10.00]甲\n[00:15.00]<00:15.00>Three<00:16.00>Four",
            durationSeconds: 23, filterInfoLines: false).Lines;
        var first = lines.Single(line => line.Text == "OneTwo");
        Assert.AreEqual(2, first.Words.Count);
        Assert.AreEqual(15d, first.Words[1].End);
        Assert.AreEqual(23d, lines.Last().Words[1].End);
    }

    [TestMethod]
    public void Bug1007_LeadingBomWorksForWrappedAndTimedInputs()
    {
        const string xml = """<QrcInfos><Lyric_1 LyricContent="[5000,1000]A(5000,400)B(5400,600)" /></QrcInfos>""";
        const string json = """{"yrc":{"lyric":"[1000,2000](1000,500,0)A(1500,500,0)B"}}""";
        const string ttml = """<tt xmlns="http://www.w3.org/ns/ttml"><body><div><p begin="00:01.00">Hi</p></div></body></tt>""";
        foreach (var value in new[] { xml, json, ttml, "[00:10.00]Hi" })
        {
            var format = LyricsFormatDetector.Detect(value);
            Assert.AreNotEqual(LyricsRawTypes.Unknown, format);
            Assert.AreEqual(format, LyricsFormatDetector.Detect(" \uFEFF" + value));
            Assert.AreEqual(LyricsFormatDetector.TryUnwrap(value, format), LyricsFormatDetector.TryUnwrap("\uFEFF" + value, format));
        }
        Assert.AreEqual("AB", LyricsTextParser.Parse("\uFEFF" + json).Lines.Single().Text);
    }

    [TestMethod]
    public void Bug1008_MalformedAndOverDeepDocumentsFallBackWithoutThrowing()
    {
        var deep = """<tt xmlns="http://www.w3.org/ns/ttml">""" + string.Concat(Enumerable.Repeat("<div>", 70)) +
            string.Concat(Enumerable.Repeat("</div>", 70)) + "</tt>";
        foreach (var value in new[] { deep, """<!DOCTYPE tt><tt xmlns="http://www.w3.org/ns/ttml" />""",
            """<!DOCTYPE x><Lyric_1 LyricContent="[5000,1000]A(5000,400)" />""",
            """{"yrc":{"lyric":"\ud800"}}""" })
            Assert.AreEqual(0, LyricsTextParser.Parse(value).Lines.Count);
        _ = LyricsTextParser.Parse("{Intro}\n[1000,1000](1000,500,0)A");
        _ = LyricsTextParser.Parse("[0]Hello(1000,500)\n[6](bg)");
    }

    [TestMethod]
    public void Bug1009_RepeatStampsRebaseWordsAndLeadingTextIsPreserved()
    {
        var lines = LyricsTextParser.Parse(
            "[00:10.00][01:20.00]Pre<00:10.00>A<00:10.50>B<00:11.00>\n[01:25.00]End", filterInfoLines: false).Lines;
        Assert.AreEqual(3, lines.Count);
        Assert.AreEqual(2, lines[1].Words.Count);
        Assert.AreEqual("PreAB", string.Concat(lines[1].Words.Select(x => x.Text)));
        Assert.AreEqual(80d, lines[1].Words[0].Start);
        Assert.AreEqual(81d, lines[1].Words[1].End);
    }

    [DataTestMethod]
    [DataRow("[15000,1000]A(15000,500)B(15500,500)")]
    [DataRow("[15000,1000]<0,500,0>A<500,500,0>B")]
    [DataRow("[15000,1000](15000,500,0)A(15500,500,0)B")]
    public void Bug1009_SignedOffsetsAreValidatedBeforeLibraryParsing(string text)
    {
        Assert.AreEqual(15d, LyricsTextParser.Parse("[offset:-2147483648]\n" + text).Lines.Single().Start);
        Assert.AreEqual(16.2d, LyricsTextParser.Parse("[offset:-1200]\n" + text).Lines.Single().Start);
        Assert.AreEqual(0, LyricsTextParser.Parse("[999999999:00.00]A").Lines.Count);
    }

    [TestMethod]
    public void Bug1010_FullQrcHandlesMalformedAttributeAndDecodesEscapesOnlyOnce()
    {
        const string xml = """<Lyric_1 LyricContent='[5000,1000]A & B(5000,400)C(5400,600)' Note="meta"/>""";
        Assert.AreEqual("[5000,1000]A & B(5000,400)C(5400,600)", LyricsFormatDetector.TryUnwrap(xml, LyricsRawTypes.QrcFull));
        const string normal = """<Lyric_1 LyricContent="[5000,1000]A&amp;amp;(5000,400)B(5400,600)" />""";
        Assert.AreEqual("A&amp;B", LyricsTextParser.Parse(normal).Lines.Single().Text);
    }

    [TestMethod]
    public void Bug1011_TtmlRolesDoNotPolluteTheFinalSyllable()
    {
        const string text = """
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata">
              <body><div><p begin="00:00:01.000" end="00:00:04.000"><span begin="00:00:01.000" end="00:00:02.000">A</span><span begin="00:00:02.000" end="00:00:04.000">B</span><span ttm:role="x-translation">甲乙</span><span ttm:role="x-roman">a b</span></p></div></body>
            </tt>
            """;
        var line = LyricsTextParser.Parse(text, filterInfoLines: false).Lines.Single();
        Assert.AreEqual("AB", line.Text);
        Assert.AreEqual("甲乙", line.Translation);
        Assert.AreEqual("a b", line.Romanization);
        Assert.AreEqual("B", line.Words.Last().Text);
    }

    [TestMethod]
    public void Bug1011_BackgroundVocalHasItsOwnLineAndTiming()
    {
        var lines = LyricsTextParser.Parse("[0]Lead(1000,500)\n[6]Back(1100,500)", filterInfoLines: false).Lines;
        Assert.AreEqual(2, lines.Count);
        Assert.IsFalse(lines[0].IsBackground);
        Assert.AreEqual("Lead", lines[0].Text);
        Assert.IsTrue(lines[1].IsBackground);
        Assert.AreEqual("Back", lines[1].Text);
        Assert.AreEqual(1.1, lines[1].Start, 0.001);
    }

    [TestMethod]
    public void Bug1012_OnlyExplicitCreditsAndPlaceholdersDoNotBlockProviderFallback()
    {
        const string body = "[00:00.00]作词: Example\n[00:00.50]作曲: Example\n[00:01.00]暂无歌词";
        Assert.AreEqual(0, LyricsTextParser.Parse(body).Lines.Count);
        Assert.AreEqual(2, LyricsTextParser.Parse(body, filterInfoLines: false).Lines.Count);
        Assert.AreEqual(0, LyricsTextParser.Parse("[1000,1000]作词: A(1000,500)").Lines.Count);
        Assert.AreEqual(0, LyricsTextParser.Parse("[1000,1000](1000,500,0)作曲: A").Lines.Count);
        Assert.AreEqual(1, LyricsTextParser.Parse("[00:00.00]A real line about writing songs").Lines.Count);
    }

    [TestMethod]
    public void Bug1243_LeadSurvivesHarmonyAndStrayTtmlParagraphs()
    {
        var lines = LyricTimingPolicy.Resolve([new(1, null, "lead"), new(1.1, 2, "harmony", IsBackground: true),
            new(5, null, "next")], 8);
        Assert.AreEqual(5d, lines[0].End);
        Assert.AreEqual(0, LyricLineIndexPolicy.FindIndex(lines, 1.5));
        var result = new LyricsResult("test", new(lines, LyricsSyncType.LineSynced, "Lrc"));
        var presenter = new LyricLinePresenter();
        Assert.AreEqual("next", presenter.Update(result, 1).NextText);
        Assert.AreEqual("lead", presenter.Update(result, 1.2).Text);
        const string xml = """
            <tt xmlns="http://www.w3.org/ns/ttml" xmlns:ttm="http://www.w3.org/ns/ttml#metadata">
              <body><div><p>ignore</p><p begin="00:00:00.500"></p>
              <p begin="00:00:01.000" end="00:00:04.000"><span begin="00:00:01.000" end="00:00:04.000">A</span>
              <span ttm:role="x-bg"><span begin="00:00:01.200" end="00:00:02.000">B</span><span ttm:role="x-translation">乙</span></span>
              <span ttm:role="x-translation">甲</span></p></div></body>
            </tt>
            """;
        Assert.AreEqual("甲", LyricsTextParser.Parse(xml, filterInfoLines: false).Lines.First(l => !l.IsBackground).Translation);
    }

    [TestMethod]
    public void Bug1244_CreditsQuotesReverseAliasesAndRoundedTranslations()
    {
        const string qrc = "[0,1000]Title - Artist(0,500)\n[1000,500]作词: A(1000,500)\n[2000,500]作曲: B(2000,500)";
        Assert.AreEqual(0, LyricsTextParser.Parse(qrc).Lines.Count);
        var duet = LyricsTextParser.Parse("[00:10.00]A\n[00:10.05]B", "[00:10.05]甲\n[00:10.05]乙", filterInfoLines: false);
        CollectionAssert.AreEqual(new[] { "甲", "乙" }, duet.Lines.Select(x => x.Translation).ToArray());
        var repeated = LyricsTextParser.Parse("[01:20.00][00:10.00]<00:10.00>one<00:11.00>two<00:12.00>");
        Assert.AreEqual(2, repeated.Lines.Count);
        Assert.IsTrue(repeated.Lines.All(x => x.Words.Count == 2));
        const string xml = """<Lyric_1 LyricContent="[5000,1000]A "/> B(5000,400)C(5400,600)" Note="extra"/>""";
        Assert.AreEqual("[5000,1000]A \"/> B(5000,400)C(5400,600)", LyricsFormatDetector.TryUnwrap(xml, LyricsRawTypes.QrcFull));
    }

    [TestMethod]
    public void Bug1245_PlaceholdersNeverReplaceAHumanLine()
    {
        foreach (string marker in new[] { "純音樂請欣賞", "♪纯音乐，请您欣赏！♫", "純音樂，請您欣賞!" })
            Assert.IsTrue(LyricPlaceholderPolicy.IsPlaceholder(marker));
        foreach (string marker in new[] { "\u200B//\uFEFF", "……", "♪", "♫", "*", "\u2060", "原" })
        {
            var line = new LyricLine(1, 2, "原") { Translation = marker, Romanization = "yuan" };
            Assert.AreEqual("yuan", LyricLanguagePresentationPolicy.ResolveLine(line,
                AFMediaBar.Classes.Settings.LyricsLanguageMode.Bilingual).SecondaryText);
        }
        var original = new LyricLine(1, 2, "原") { Translation = "translation", IsBackground = true, HasExplicitEnd = false };
        var translated = LyricLanguagePresentationPolicy.ResolveLine(original,
            AFMediaBar.Classes.Settings.LyricsLanguageMode.TranslationFirst);
        Assert.IsTrue(translated.TimingLine is { HasExplicitEnd: false, IsBackground: true });
    }

    [TestMethod]
    public void Bug1265_KrcMissingInitialBracketRestoresOnlyAnIntactCue()
    {
        const string sample = "[100,1200]<0,1200,0>Sample\n[1300,700]<0,700,0>Next";
        Assert.AreEqual(sample, KugouLyricsProvider.RestoreFirstCue(sample[1..]));
        Assert.AreEqual(sample, KugouLyricsProvider.RestoreFirstCue(sample));
        Assert.AreEqual("", KugouLyricsProvider.RestoreFirstCue(""));
        Assert.AreEqual("1,2] Example", KugouLyricsProvider.RestoreFirstCue("1,2] Example"));
        LyricsMatchPolicy.InitializeConversion();
        Parallel.For(0, 12, _ => LyricsMatchPolicy.InitializeConversion());
    }
}
