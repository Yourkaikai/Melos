using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PanelMelodyPolicyTests
{
    [TestMethod]
    [DataRow(0d)]
    [DataRow(70d)]
    public void Bug461_FilledWindowsAreNotInstrumentalWithOrWithoutAPresenter(double duration)
    {
        var doc = LyricsTextParser.Parse("[00:10.00]First\n[00:33.00]Last", durationSeconds: duration);
        doc = LyricTimingPolicy.WithDisplayOffset(new LyricsResult("fixture", doc), 10).Document;
        foreach (double position in new[] { 25, 46 })
        {
            foreach (var hint in new LyricLine?[] { null, doc.Lines[0], doc.Lines[1] })
                Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, hint, position, duration));
        }
    }

    [TestMethod]
    public void Bug461_TimedBlankAndLastWordAreEvidenceButStaleLinesDoNotOverrideTheClock()
    {
        var doc = LyricsTextParser.Parse("[00:10.00]First\n[00:12.00]\n[00:23.00]Second", durationSeconds: 60);
        Assert.AreEqual(2, doc.Lines.Count);
        Assert.IsTrue(doc.Lines[0].HasExplicitEnd);
        Assert.AreEqual(PanelMelodyStageMode.Interlude, PanelMelodyPolicy.ResolveMode(true, true, doc, doc.Lines[1], 15, 60, out var span));
        Assert.AreEqual((12d, 23d), span);
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, doc.Lines[0], 27, 60));
        var word = new LyricLine(10, 60, "Final") { HasExplicitEnd = false, Words = [new(10, 14, "Final"), new(14, 60, " ")] };
        var timed = new LyricDocument([word], LyricsSyncType.SyllableSynced, "fixture");
        Assert.AreEqual(PanelMelodyStageMode.Outro, PanelMelodyPolicy.ResolveMode(true, true, timed, null, 17, 60));
    }

    [TestMethod]
    public void NoLyricsConnectedTrackActivatesNoLyricsMode()
    {
        Assert.AreEqual(
            PanelMelodyStageMode.NoLyrics,
            PanelMelodyPolicy.ResolveMode(isConnected: true, lyricsVisible: true, document: null, currentLine: null, position: 24, duration: 195));

        var emptyDoc = new LyricDocument(Array.Empty<LyricLine>(), LyricsSyncType.LineSynced, "LRC");
        Assert.AreEqual(
            PanelMelodyStageMode.NoLyrics,
            PanelMelodyPolicy.ResolveMode(isConnected: true, lyricsVisible: true, document: emptyDoc, currentLine: null, position: 24, duration: 195));
    }

    [TestMethod]
    public void DisconnectedOrHiddenLyricsKeepMelodyStageHidden()
    {
        Assert.AreEqual(
            PanelMelodyStageMode.Hidden,
            PanelMelodyPolicy.ResolveMode(isConnected: false, lyricsVisible: true, document: null, currentLine: null, position: 10, duration: 180));

        Assert.AreEqual(
            PanelMelodyStageMode.Hidden,
            PanelMelodyPolicy.ResolveMode(isConnected: true, lyricsVisible: false, document: null, currentLine: null, position: 10, duration: 180));
    }

    [TestMethod]
    public void GenuineIntroInterludeAndOutroActivateInterludeWithoutFlashingOnShortGaps()
    {
        var lines = new[]
        {
            new LyricLine(10.0, 14.0, "First phrase"),
            new LyricLine(14.4, 18.0, "Immediate follow-up"), // 0.4s short vocal breath -> must NOT flash melody
            new LyricLine(26.0, 30.0, "After instrumental solo") // 8.0s real interlude
        };
        var doc = new LyricDocument(lines, LyricsSyncType.LineSynced, "LRC");

        // Long intro: active at 3s, fades out cleanly right before vocals enter at 9.6s
        Assert.AreEqual(PanelMelodyStageMode.Interlude, PanelMelodyPolicy.ResolveMode(true, true, doc, null, position: 3.0, duration: 48));
        Assert.AreEqual(PanelMelodyStageMode.VocalLeadIn, PanelMelodyPolicy.ResolveMode(true, true, doc, null, position: 9.6, duration: 48));

        // Active lyric line suppresses melody stage
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, lines[0], position: 12.0, duration: 48));

        // Short 0.4s breath between consecutive lines stays hidden
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, null, position: 14.2, duration: 48));

        // Genuine 8s instrumental interlude enters after short grace and exits ahead of next phrase
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, null, position: 18.2, duration: 48));
        Assert.AreEqual(PanelMelodyStageMode.Interlude, PanelMelodyPolicy.ResolveMode(true, true, doc, null, position: 21.5, duration: 48));
        Assert.AreEqual(PanelMelodyStageMode.VocalLeadIn, PanelMelodyPolicy.ResolveMode(true, true, doc, null, position: 25.6, duration: 48));

        // Genuine outro after final line -> Outro mode (no upcoming lyric below)
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, null, position: 30.3, duration: 48));
        Assert.AreEqual(PanelMelodyStageMode.Outro, PanelMelodyPolicy.ResolveMode(true, true, doc, null, position: 34.0, duration: 48));

        // Production path: LyricLineIndexPolicy retains previous line as currentLine after line.End!
        // Mid-song interlude and outro MUST still activate when currentLine is passed, while live singing stays Hidden.
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, lines[1], position: 16.0, duration: 48));
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, lines[1], position: 18.2, duration: 48));
        Assert.AreEqual(PanelMelodyStageMode.Interlude, PanelMelodyPolicy.ResolveMode(true, true, doc, lines[1], position: 21.5, duration: 48));
        Assert.AreEqual(PanelMelodyStageMode.VocalLeadIn, PanelMelodyPolicy.ResolveMode(true, true, doc, lines[1], position: 25.6, duration: 48));
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, lines[2], position: 28.0, duration: 48));
        Assert.AreEqual(PanelMelodyStageMode.Outro, PanelMelodyPolicy.ResolveMode(true, true, doc, lines[2], position: 34.0, duration: 48));
    }

    [TestMethod]
    public void CapsuleWaitsForActualWordOnsetsAndKeepsMotionThroughShortBreaths()
    {
        var first = new LyricLine(10, 12, "慢慢") { Words = [new(10.4, 11.0, "慢慢")] };
        var middle = new LyricLine(12, 20, "我们回来")
        {
            Words = [new(12.4, 13.0, "我们"), new(18.3, 19.0, "回来")]
        };
        var last = new LyricLine(24, 29, "再见") { Words = [new(24.9, 26.0, "再见")] };
        var timeline = new CapsuleVocalTimeline(new LyricDocument([first, middle, last], LyricsSyncType.MixedSynced, "QRC"), 42);

        Assert.IsFalse(timeline.Contains(10.39));
        Assert.IsTrue(timeline.Contains(10.4));
        Assert.IsTrue(timeline.Contains(12.2));
        Assert.IsFalse(timeline.Contains(18.29));
        Assert.IsTrue(timeline.Contains(18.3));
        Assert.IsFalse(timeline.Contains(24.89));
        Assert.IsTrue(timeline.Contains(24.9));
        Assert.IsTrue(timeline.Contains(26.3));
        Assert.IsFalse(timeline.Contains(30));
    }

    [TestMethod]
    public void CapsuleDoesNotInferInstrumentalTimeFromCompletedLrcWindows()
    {
        const string source = "[00:10.00]第一句\n[00:33.00]最后一句";
        var knownDuration = LyricsTextParser.Parse(source, durationSeconds: 50);
        var calibrated = LyricTimingPolicy.WithDisplayOffset(new LyricsResult("fixture", knownDuration), 10).Document;
        var timeline = new CapsuleVocalTimeline(calibrated, 50);

        Assert.IsFalse(timeline.Contains(8.99));
        Assert.IsTrue(timeline.Contains(9));
        Assert.IsTrue(timeline.Contains(27));
        Assert.IsTrue(timeline.Contains(49.8));

        var noDuration = new CapsuleVocalTimeline(LyricsTextParser.Parse(source), 0);
        Assert.IsTrue(noDuration.Contains(43));
    }

    [TestMethod]
    public void CapsuleTreatsStandaloneSectionsAndCreditsAsInstrumentalWithoutFilteringSungText()
    {
        var document = new LyricDocument([
            new LyricLine(0, 4, "作曲：某某"),
            new LyricLine(4, 8, "（前奏）"),
            new LyricLine(8, 12, "在间奏里想起你"),
            new LyricLine(10, 17, "[间奏]"),
            new LyricLine(17, 20, "新的声音")], LyricsSyncType.LineSynced, "LRC");
        var timeline = new CapsuleVocalTimeline(document, 32);

        Assert.IsFalse(timeline.Contains(1));
        Assert.IsFalse(timeline.Contains(5));
        Assert.IsTrue(timeline.Contains(8));
        Assert.IsTrue(timeline.Contains(9.99));
        Assert.IsFalse(timeline.Contains(10));
        Assert.IsFalse(timeline.Contains(16.99));
        Assert.IsTrue(timeline.Contains(17));

        var instrumental = new LyricDocument([new LyricLine(0, 40, "纯音乐，请欣赏")], LyricsSyncType.LineSynced, "LRC");
        Assert.IsFalse(new CapsuleVocalTimeline(instrumental, 40).Contains(25));
    }

    [STATestMethod]
    public void CapsuleVocalStateFollowsTheDisplayedSnapshotAndLyricsSwitch()
    {
        var previous = SettingsManager.Current;
        SettingsManager.Current = new AppSettings { LyricsEnabled = true };
        Window? host = null;
        try
        {
            var capsule = new TaskBarMediaControl();
            host = new Window
            {
                Content = capsule, Left = -20000, Top = -20000, Width = 340, Height = 90,
                ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None
            };
            host.Show();
            capsule.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            var reporting = MediaSnapshot.Disconnected with
            {
                IsConnected = true, IsPlaying = true, SourceId = "test-player", Title = "Vocal fixture", Duration = 60, Position = 10.5
            };
            capsule.UpdateSongInfo(reporting);
            Assert.IsFalse(capsule.CapsuleHasVocalLine, "Waiting for lyrics leaves the outline steady.");

            var line = new LyricLine(10, 16, "第一句") { Words = [new(10.4, 11.0, "第一句")] };
            var lyrics = new LyricsResult("fixture", new LyricDocument([line], LyricsSyncType.SyllableSynced, "YRC"));
            var loaded = reporting with { Lyrics = lyrics };
            capsule.UpdateSongInfo(loaded);
            Assert.IsTrue(capsule.CapsuleHasVocalLine, "Late lyrics can begin flowing within a current word.");
            SettingsManager.Current.LyricsEnabled = false;
            Assert.IsFalse(capsule.CapsuleHasVocalLine);
            SettingsManager.Current.LyricsEnabled = true;
            capsule.UpdateSongInfo(loaded with { IsPlaying = false });
            Assert.IsFalse(capsule.CapsuleHasVocalLine, "A paused lyric stays readable without driving moving light.");
            capsule.UpdateSongInfo(loaded with { Position = 10.2 });
            Assert.IsFalse(capsule.CapsuleHasVocalLine, "Seeking before the first word does not open the flow early.");
            capsule.UpdateSongInfo(loaded with { Position = 10.2, Lyrics = LyricTimingPolicy.WithDisplayOffset(lyrics, 5) });
            Assert.IsTrue(capsule.CapsuleHasVocalLine, "Calibration moves the vocal onset along with the displayed lyrics.");
            capsule.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Vertical, 100, 100);
            Assert.IsTrue(capsule.CapsuleHasVocalLine, "A visible lyric in the vertical taskbar uses the same vocal interval.");
            capsule.ApplyLayout(WindowMode.DynamicIsland, LayoutOrientation.Horizontal, 100, 100);
            Assert.IsFalse(capsule.CapsuleHasVocalLine, "The dynamic island keeps its own presentation behavior.");
            capsule.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            capsule.UpdateSongInfo(reporting with { Title = "Track without lyrics", Position = 0 });
            Assert.IsFalse(capsule.CapsuleHasVocalLine, "A new track does not retain the prior lyric's state.");
        }
        finally
        {
            host?.Close();
            SettingsManager.Current = previous;
        }
    }

    [TestMethod]
    public void AutoStyleMatchesTrackMoodAndHonorsExplicitSelection()
    {
        Assert.AreEqual(PanelMelodyStyle.FrostedCadence, PanelMelodyPolicy.ResolveEffectiveStyle(PanelMelodyStyle.Auto, "Are you Lost 梦核", "SereinFlipped"));
        Assert.AreEqual(PanelMelodyStyle.FrostedCadence, PanelMelodyPolicy.ResolveEffectiveStyle(PanelMelodyStyle.Auto, "Clair de Lune (Piano Solo)", "Claude Debussy"));
        Assert.AreEqual(PanelMelodyStyle.VelvetFilaments, PanelMelodyPolicy.ResolveEffectiveStyle(PanelMelodyStyle.Auto, "Main Theme (Original Soundtrack)", "Hans Zimmer"));

        // Explicit choice always overrides Auto heuristics
        Assert.AreEqual(PanelMelodyStyle.VelvetFilaments, PanelMelodyPolicy.ResolveEffectiveStyle(PanelMelodyStyle.VelvetFilaments, "Are you Lost 梦核", "SereinFlipped"));
        Assert.AreEqual(PanelMelodyStyle.FrostedCadence, PanelMelodyPolicy.ResolveEffectiveStyle(PanelMelodyStyle.FrostedCadence, "Main Theme (Original Soundtrack)", "Hans Zimmer"));

        // Untagged track resolves deterministically to one of the 2 concrete styles
        var untaggedA = PanelMelodyPolicy.ResolveEffectiveStyle(PanelMelodyStyle.Auto, "Untitled 04", "Unknown");
        var untaggedB = PanelMelodyPolicy.ResolveEffectiveStyle(PanelMelodyStyle.Auto, "Untitled 04", "Unknown");
        Assert.AreEqual(untaggedA, untaggedB);
        Assert.AreNotEqual(PanelMelodyStyle.Auto, untaggedA);
    }

    [TestMethod]
    public void MelodyBandEdgesAndSpectralFocusStayOrderedAndBounded()
    {
        var edges = PanelMelodyPolicy.CreateMelodyBandEdges();
        Assert.AreEqual(PanelMelodyPolicy.MelodyBandCount + 1, edges.Length);
        Assert.AreEqual(PanelMelodyPolicy.FirstMelodyEdgeHz, edges[0]);
        Assert.AreEqual(PanelMelodyPolicy.LastMelodyEdgeHz, edges[^1]);
        for (int i = 1; i < edges.Length; i++)
            Assert.IsTrue(edges[i] > edges[i - 1], $"Edge {i} should increase monotonically.");

        // Silence centers at 0.5 with zero energy
        var silent = new float[PanelMelodyPolicy.MelodyBandCount];
        double silentFocus = PanelMelodyPolicy.ComputeSpectralFocus(silent, out double silentEnergy, out double silentBass);
        Assert.AreEqual(0.5, silentFocus, 0.001);
        Assert.AreEqual(0.0, silentEnergy, 0.001);
        Assert.AreEqual(0.0, silentBass, 0.001);

        // High-mid melodic cluster pulls focus rightward above 0.6
        var highMid = new float[PanelMelodyPolicy.MelodyBandCount];
        for (int i = 20; i <= 26; i++) highMid[i] = 0.85f;
        double highFocus = PanelMelodyPolicy.ComputeSpectralFocus(highMid, out double highEnergy, out _);
        Assert.IsTrue(highFocus > 0.62, $"Expected rightward focus for upper-mid melody, got {highFocus:F3}.");
        Assert.IsTrue(highEnergy > 0.15);
    }

    [TestMethod]
    public void MelodyPalettePreservesContrastSpecularPolarityAndMonochromeNeutrality()
    {
        // 1. Deep Cobalt Dark cover -> hue-optimal vivid sapphire chroma (not chalky bleached white), strong contrast
        var cobaltField = PanelColorFieldPolicy.BuildFromColor(
            Color.FromRgb(0x2B, 0x67, 0xB8),
            Color.FromRgb(0xE8, 0xC6, 0xA8),
            isLightCover: false,
            isChromatic: true);
        var cobaltPalette = PanelMelodyPolicy.ResolveMelodyPalette(cobaltField);
        Assert.IsFalse(cobaltPalette.IsLightSurface);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(cobaltPalette.MelodicTone, cobaltField.FieldMid) >= 4.6);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(cobaltPalette.PeakTone, cobaltField.FieldMid) >= 6.2);
        Assert.IsTrue(cobaltPalette.MelodicTone.B - cobaltPalette.MelodicTone.R >= 35,
            $"Cobalt melody should stay genuinely sapphire-tinted, not bleached gray: {cobaltPalette.MelodicTone}.");

        // 2. Monochrome Dark cover -> neutral platinum with near-zero channel spread
        var monoField = PanelColorFieldPolicy.BuildFromColor(
            Color.FromRgb(0x40, 0x40, 0x40),
            null,
            isLightCover: false,
            isChromatic: false);
        var monoPalette = PanelMelodyPolicy.ResolveMelodyPalette(monoField);
        int monoSpread = Math.Max(monoPalette.MelodicTone.R, Math.Max(monoPalette.MelodicTone.G, monoPalette.MelodicTone.B)) -
                         Math.Min(monoPalette.MelodicTone.R, Math.Min(monoPalette.MelodicTone.G, monoPalette.MelodicTone.B));
        Assert.IsTrue(monoSpread <= 6, $"Monochrome cover should remain neutral platinum, spread={monoSpread}.");

        // 3. Light Alabaster cover -> refined gallery-etching contrast (never harsh black charcoal overpowering title), sunlit white specular
        var lightField = PanelColorFieldPolicy.BuildFromColor(
            Color.FromRgb(0xF2, 0xEE, 0xE6),
            Color.FromRgb(0x70, 0x90, 0xB0),
            isLightCover: true,
            isChromatic: false);
        var lightPalette = PanelMelodyPolicy.ResolveMelodyPalette(lightField);
        Assert.IsTrue(lightPalette.IsLightSurface);
        double lightMelContrast = PanelArtworkPalettePolicy.ContrastRatio(lightPalette.MelodicTone, lightField.FieldMid);
        double lightPeakContrast = PanelArtworkPalettePolicy.ContrastRatio(lightPalette.PeakTone, lightField.FieldMid);
        Assert.IsTrue(lightMelContrast is >= 2.15 and <= 5.5, $"Alabaster melodic tone should stay gallery-soft, got contrast={lightMelContrast:F2}.");
        Assert.IsTrue(lightPeakContrast >= 2.95, $"Alabaster peak tone contrast={lightPeakContrast:F2}.");
        Assert.IsTrue(lightPalette.SpecularTone.R >= 250 && lightPalette.SpecularTone.G >= 248 && lightPalette.SpecularTone.B >= 245,
            "Alabaster glass catchlights must stay sunlit paper-white.");
    }

    [TestMethod]
    public void Bug462_QuietDotsAndOffSurviveSettingsAndStyleResolution()
    {
        foreach (var style in new[] { PanelMelodyStyle.Dots, PanelMelodyStyle.Off })
        {
            var settings = new FullPanelPresentationSettings { MelodyStyle = style }.Normalize();
            Assert.AreEqual(style, settings.MelodyStyle);
            Assert.AreEqual(style, PanelMelodyPolicy.ResolveEffectiveStyle(settings.MelodyStyle, "Piano", "Solo"));
        }
        var retired = new FullPanelPresentationSettings { MelodyStyle = (PanelMelodyStyle)2 };
        Assert.AreEqual(PanelMelodyStyle.Auto, retired.Normalize().MelodyStyle);
    }

    [TestMethod]
    public void Bug462_OnlyTheVocalPickupLightsDotsAndTheyClearBeforeTheLyricMoves()
    {
        static int Lit(double remaining) => Enumerable.Range(0, 3).Count(i =>
            PanelMelodyStage.DotPose(i, remaining, reduced: false).Opacity > .9);

        Assert.AreEqual(0, Lit(10));
        Assert.AreEqual(1, Lit(1.98));
        Assert.AreEqual(2, Lit(1.5));
        Assert.AreEqual(3, Lit(1.23));
        for (int i = 0; i < 3; i++)
        {
            Assert.AreEqual(PanelMelodyStage.DotPose(i, 10, false), PanelMelodyStage.DotPose(i, 4, false));
            Assert.AreEqual(PanelMelodyStage.DotPose(i, 10, true), PanelMelodyStage.DotPose(i, .70, true));
            Assert.AreEqual(0d, PanelMelodyStage.DotPose(i, .70, false).Opacity, 1e-6);
        }
    }

    [TestMethod]
    public void Bug486_LegacySettingsUseInlineDotsAndRememberCenteringWithoutChangingStyles()
    {
        var legacy = JsonSerializer.Deserialize<FullPanelPresentationSettings>("{}").Normalize();
        Assert.IsTrue(legacy.DotsInLyricLine);
        var centered = legacy with
        {
            DotsInLyricLine = false,
            InterludeStyle = PanelMelodyStyle.Dots,
            MelodyStyle = PanelMelodyStyle.FrostedCadence
        };
        var roundTrip = JsonSerializer.Deserialize<FullPanelPresentationSettings>(JsonSerializer.Serialize(centered)).Normalize();
        Assert.IsFalse(roundTrip.DotsInLyricLine);
        Assert.AreEqual(centered.InterludeStyle, roundTrip.InterludeStyle);
        Assert.AreEqual(centered.MelodyStyle, roundTrip.MelodyStyle);
    }

    [TestMethod]
    [DataRow(214d, 80d, 2.4d)]
    [DataRow(320d, 120d, 3.2d)]
    public void Bug486_DotsKeepTheLyricInsetWithOrWithoutAnUpcomingLine(double width, double height, double radius)
    {
        var resting = PanelMelodyStage.DotPose(0, 10, reduced: true);
        var inline = PanelMelodyStage.DotOrigin(width, height, radius, inline: true, preview: false);
        var preview = PanelMelodyStage.DotOrigin(width, height, radius, inline: true, preview: true);
        double left = inline.X + radius * (resting.Offset - resting.Radius);
        Assert.IsTrue(left >= 0 && left < 1, $"First dot inset: {left}");
        Assert.AreEqual(inline.X, preview.X);
        var outro = PanelMelodyStage.DotOrigin(width, height, radius, inline: true, preview: false, outro: true);
        Assert.AreEqual(inline.X, outro.X);
        Assert.IsTrue(preview.Y < inline.Y && inline.Y < outro.Y);
        foreach (bool hasNext in new[] { true, false })
            Assert.AreEqual(width / 2, PanelMelodyStage.DotOrigin(width, height, radius, false, hasNext).X);
    }

    [TestMethod]
    public void Bug486_AtFourNineteenTheOutroKeepsTheFinalLyricAndSkipsEmptyTimingMarkers()
    {
        var last = new LyricLine(244, 253, "Final line") { Translation = "最后一句" };
        var doc = new LyricDocument([new LyricLine(221, 233, "Earlier"), last, new LyricLine(254, 281, " ")],
            LyricsSyncType.LineSynced, "fixture");
        Assert.AreEqual(PanelMelodyStageMode.Outro, PanelMelodyPolicy.ResolveMode(true, true, doc, null, 259, 281));
        var rows = TaskbarFullPanelWindow.ResolveOutroRows(doc);
        Assert.IsTrue(rows.InlineOutro);
        Assert.AreSame(last, rows.Previous);
        Assert.IsNull(rows.Next);
        Assert.IsNull(rows.Edge);
        Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, last, 247, 281));
    }

    [TestMethod]
    public void InterludeAndMissingLyricsHaveIndependentStyles()
    {
        var defaults = new FullPanelPresentationSettings().Normalize();
        Assert.AreEqual(PanelMelodyStyle.Dots, defaults.InterludeStyle);
        Assert.AreEqual(PanelMelodyStyle.Auto, defaults.MelodyStyle);
        foreach (var style in Enum.GetValues<PanelMelodyStyle>())
        {
            var saved = (defaults with { InterludeStyle = style, MelodyStyle = PanelMelodyStyle.Off }).Normalize();
            Assert.AreEqual(style, saved.InterludeStyle);
            Assert.AreEqual(PanelMelodyStyle.Off, saved.MelodyStyle);
        }
        Assert.AreEqual(PanelMelodyStyle.Dots,
            (defaults with { InterludeStyle = (PanelMelodyStyle)2 }).Normalize().InterludeStyle);
    }

    [TestMethod]
    public void WavesHoldTheirWidthUntilThePickupAndLeaveSpaceForTheLyric()
    {
        var wait = PanelMelodyStage.InterludePose(12, false);
        Assert.AreEqual(wait, PanelMelodyStage.InterludePose(4, false));
        var pickup = PanelMelodyStage.InterludePose(1.44, false);
        var fold = PanelMelodyStage.InterludePose(1.05, false);
        Assert.AreEqual(wait.Width, pickup.Width);
        Assert.IsTrue(pickup.Height > wait.Height && pickup.Opacity > wait.Opacity);
        Assert.IsTrue(fold.Width < pickup.Width && fold.Height < pickup.Height && fold.Opacity < pickup.Opacity);
        Assert.AreEqual(0d, PanelMelodyStage.InterludePose(.70, false).Opacity, 1e-6);
        Assert.AreEqual(PanelMelodyStage.InterludePose(12, true), PanelMelodyStage.InterludePose(.70, true));
    }

    [TestMethod]
    public void MapAcousticFieldIsStrictlyMonotonicCoversSubBassAndPreservesTreble()
    {
        // Pure ramp FFT (0 -> 1): monotonic mapping MUST produce monotonically non-decreasing channel response with zero folds!
        var rampFft = new float[PanelMelodyPolicy.MelodyBandCount];
        for (int i = 0; i < rampFft.Length; i++)
            rampFft[i] = i / (float)(rampFft.Length - 1);

        var c1Ramp = new double[40];
        PanelMelodyPolicy.MapAcousticField(rampFft, PanelMelodyStyle.VelvetFilaments, c1Ramp, 1.0);
        for (int i = 2; i < c1Ramp.Length - 1; i++)
            Assert.IsTrue(c1Ramp[i] >= c1Ramp[i - 1] - 1e-6, $"Detected non-monotonic fold at channel {i}: {c1Ramp[i - 1]:F4} -> {c1Ramp[i]:F4}");

        // Pure sub-bass impulse (band 0 = 58 Hz) MUST be sampled cleanly on the left wing (never dropped!)
        var subBassFft = new float[PanelMelodyPolicy.MelodyBandCount];
        subBassFft[0] = 1.0f;
        var c1Sub = new double[40];
        PanelMelodyPolicy.MapAcousticField(subBassFft, PanelMelodyStyle.VelvetFilaments, c1Sub, 1.0);
        Assert.IsTrue(c1Sub[0] > 0.5, $"Sub-bass band 0 must not be dropped, got c1Sub[0]={c1Sub[0]:F3}.");

        // Pure treble shimmer (last band = 11.5 kHz) MUST reach the right flank cleanly
        var trebleFft = new float[PanelMelodyPolicy.MelodyBandCount];
        trebleFft[^1] = 1.0f;
        var c1Treble = new double[40];
        PanelMelodyPolicy.MapAcousticField(trebleFft, PanelMelodyStyle.VelvetFilaments, c1Treble, 1.0);
        Assert.IsTrue(c1Treble[^1] > 0.5, $"Treble band must reach right edge cleanly, got c1Treble[^1]={c1Treble[^1]:F3}.");
    }

    [TestMethod]
    public void Bug1254_ShorterOverlappingVocalCannotCutOffTheLead()
    {
        foreach (var second in new[] { 1d, 3d })
        {
            var doc = new LyricDocument([new(1, 12, "lead"), new(second, 4, "echo"), new(20, 23, "next")],
                LyricsSyncType.LineSynced, "TTML");
            Assert.IsTrue(new CapsuleVocalTimeline(doc, 30).Contains(8));
            Assert.AreEqual(PanelMelodyStageMode.Hidden, PanelMelodyPolicy.ResolveMode(true, true, doc, null, 8, 30));
            Assert.AreEqual(PanelMelodyStageMode.Interlude, PanelMelodyPolicy.ResolveMode(true, true, doc, null, 15, 30));
        }
    }
}
