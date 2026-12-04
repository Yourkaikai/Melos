using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class PanelColorFieldPolicyTests
{
    [TestMethod]
    public void ChromaticCrimsonCover_BuildsDeepRichColorFieldWithHighLyricContrast()
    {
        var crimson = Color.FromRgb(0xB8, 0x24, 0x3D);
        var palette = PanelColorFieldPolicy.BuildFromColor(crimson, null, isLightCover: false, isChromatic: true);

        Assert.IsFalse(palette.IsLightSurface);
        Assert.IsTrue(palette.FieldStart.R > palette.FieldStart.G + 30);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldStart) >= 8.0);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldMid) >= 10.0);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.DockInkStrong, palette.FieldEnd) >= 12.0);
        var playDiscOnField = CompositeOver(palette.OrbButtonStart, palette.FieldMid);
        Assert.IsTrue(palette.OrbButtonStart.A <= 0x38, "Play/Pause disc should stay translucent and melt into the card.");
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.OrbButtonInk, playDiscOnField) >= 7.5);
    }

    [TestMethod]
    public void BrightGalleryCover_ProducesLightAlabasterFieldWithDarkInkContrast()
    {
        var warmWhite = Color.FromRgb(0xEC, 0xE7, 0xDF);
        var palette = PanelColorFieldPolicy.BuildFromColor(warmWhite, null, isLightCover: true, isChromatic: false);

        Assert.IsTrue(palette.IsLightSurface);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldStart) >= 11.0);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldEnd) >= 8.0);
        var playDiscOnLight = CompositeOver(palette.OrbButtonStart, palette.FieldMid);
        Assert.IsTrue(palette.OrbButtonStart.A <= 0x28, "Light-surface Play/Pause disc should be a feather-light veil.");
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.OrbButtonInk, playDiscOnLight) >= 8.0);
    }

    [TestMethod]
    public void YellowOrGreenChromaticCover_KeepsLegibleWhiteLyricsWithoutMuddyGlare()
    {
        var vividYellow = Color.FromRgb(0xF5, 0xD2, 0x32);
        var palette = PanelColorFieldPolicy.BuildFromColor(vividYellow, null, isLightCover: false, isChromatic: true);

        Assert.IsFalse(palette.IsLightSurface);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldStart) >= 7.0);
        // Burnished gold-amber warmth (red strongly leads green and blue, avoiding olive-green mud)
        Assert.IsTrue(palette.FieldStart.R > palette.FieldStart.G + 18);
        Assert.IsTrue(palette.Orb1Core.R > palette.Orb1Core.G + 25);
        Assert.IsTrue(palette.Orb1Core.G > palette.Orb1Core.B + 50);
    }

    [TestMethod]
    public void MonochromeNoirCover_StaysNeutralSlateWithoutInventedChroma()
    {
        var gray = Color.FromRgb(0x32, 0x34, 0x38);
        var palette = PanelColorFieldPolicy.BuildFromColor(gray, null, isLightCover: false, isChromatic: false);

        Assert.IsFalse(palette.IsLightSurface);
        int spread = Math.Max(palette.FieldMid.R, Math.Max(palette.FieldMid.G, palette.FieldMid.B)) -
                     Math.Min(palette.FieldMid.R, Math.Min(palette.FieldMid.G, palette.FieldMid.B));
        Assert.IsTrue(spread <= 14);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldStart) >= 12.0);
    }

    [TestMethod]
    public void DaylightPortrait_ProjectsItsAccentOntoADarkStageAndKeepsCustomMaterialLegible()
    {
        // Synthetic daylight outdoor portrait: bright overcast sky top 36%, green foliage/hat accent, warm portrait center, cool bottom stripes.
        const int side = 36;
        var pixels = new byte[side * side * 4];
        for (int y = 0; y < side; y++)
        {
            for (int x = 0; x < side; x++)
            {
                Color c;
                if (y < 13) c = Color.FromRgb(0xF4, 0xF5, 0xF6); // bright white daylight sky
                else if (y < 24 && x >= 12 && x <= 23) c = Color.FromRgb(0xBC, 0x76, 0x4C); // central warm skin/hair
                else if (y < 24) c = Color.FromRgb(0x3D, 0x8C, 0x3A); // fresh green hat / foliage
                else c = Color.FromRgb(0x4A, 0x4E, 0x6B); // cool blue-lavender stripes

                int i = (y * side + x) * 4;
                pixels[i] = c.B; pixels[i + 1] = c.G; pixels[i + 2] = c.R; pixels[i + 3] = 255;
            }
        }
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
        bitmap.Freeze();

        var palette = PanelColorFieldPolicy.Resolve(bitmap, Color.FromRgb(0xB8, 0x70, 0x48));

        Assert.IsFalse(palette.IsLightSurface);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldMid) >= 4.5);
        var material = PanelColorFieldPolicy.Resolve(bitmap, Colors.White, useAlbumLights: false);
        Assert.IsTrue(material.IsLightSurface);
        // Orb1 should pull the cover's genuine green/cool accent rather than warm skin-brown
        Assert.IsTrue(palette.Orb1Core.G >= palette.Orb1Core.R || palette.Orb1Core.B >= palette.Orb1Core.R,
            $"Expected non-skin harmonic orb wash, got {palette.Orb1Core}");
    }

    [DataTestMethod]
    [DataRow(0xCFA336)]
    [DataRow(0x276CA7)]
    [DataRow(0xBD385E)]
    [DataRow(0x44875A)]
    public void SinglePigmentCover_UsesItsOwnHueThroughoutTheStage(int rgb)
    {
        var palette = PanelColorFieldPolicy.Resolve(CreateArtwork(rgb), Colors.HotPink, Colors.Cyan);
        var source = OklchColor.FromColor(Rgb(rgb));
        Assert.IsFalse(palette.IsLightSurface);
        foreach (var color in new[] { palette.FieldStart, palette.FieldMid, palette.FieldEnd,
                     palette.Orb1Core, palette.Orb2Core, palette.Orb3Core })
        {
            var tone = OklchColor.FromColor(color);
            // An 8-bit channel step can rotate the hue of a nearly black neutral by several degrees.
            if (color == palette.FieldStart && tone.C < 0.025) continue;
            Assert.IsTrue(OklchColor.HueDistance(source.H, tone.H) < 6, $"Unexpected hue in {color}");
        }
        AssertSameHue(Rgb(rgb), palette.LyricSung);
        var sung = OklchColor.FromColor(palette.LyricSung);
        var peak = OklchColor.FromColor(palette.LyricPeak);
        Assert.IsTrue(sung.C >= 0.022 && peak.L > sung.L && peak.C < sung.C,
            $"Expected tinted luminous sung ink and brighter purer peak: sung={palette.LyricSung} (L={sung.L:F3}, C={sung.C:F3}), peak={palette.LyricPeak} (L={peak.L:F3}, C={peak.C:F3})");
        Assert.IsTrue(OklchColor.FromColor(palette.FieldMid).L > OklchColor.FromColor(palette.FieldStart).L + 0.06);
        foreach (var surface in new[] { palette.FieldStart, palette.FieldMid, palette.Orb2Core })
        {
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, surface) >= 4.5);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(palette.LyricUnsung, surface), surface) >= 4.5);
        }
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(palette.LyricContext, palette.FieldMid), palette.FieldMid) >= 6.5);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(palette.DockInk, palette.FieldEnd), palette.FieldEnd) >= 8.0);

        var highlightFringe = palette.Orb1Core;
        highlightFringe.A = 0x33;
        var litBase = CompositeOver(highlightFringe, palette.FieldStart);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(palette.LyricUnsung, litBase), litBase) >= 4.5);
    }

    [TestMethod]
    public void CityPhoto_CompressesSecondaryRegionsIntoTheDominantHue()
    {
        var sky = Rgb(0xD6BF6B);
        var brick = Rgb(0xAC5B42);
        var shadow = Rgb(0x65486D);
        var water = Rgb(0x408E7A);
        var photo = CreateArtwork((x, y) => y < 16 ? sky : y >= 32 ? water : x < 24 ? brick : shadow);
        var palette = PanelColorFieldPolicy.Resolve(photo, Colors.SteelBlue);

        AssertSameHue(sky, palette.Orb1Core);
        double dominant = OklchColor.FromColor(sky).H;
        foreach (var sample in new[] { palette.Orb2Core, palette.Orb3Core, palette.FieldMid, palette.LyricSung })
            Assert.IsTrue(OklchColor.HueDistance(dominant, OklchColor.FromColor(sample).H) < 15);
        Assert.IsTrue(OklchColor.FromColor(palette.Orb2Core).L > OklchColor.FromColor(palette.FieldMid).L);
        Assert.IsTrue(palette.AccentCenter is { X: < 0.4, Y: > 0.6 });
        Assert.IsTrue(palette.ReflectionCenter is { Y: > 0.9 });
    }

    [DataTestMethod]
    [DataRow(145, 83)]
    [DataRow(44, 245)]
    public void BroadRegionOfMutedShades_DyesTheStageAndLyricsDespiteASaturatedAccent(int dominantHue, int accentHue)
    {
        int[] hueOffsets = [-14, -2, 12, 25];
        var shades = hueOffsets.Select(offset => new OklchColor(0.54, 0.066, dominantHue + offset).ToColor()).ToArray();
        var accent = new OklchColor(0.72, 0.14, accentHue).ToColor();
        var artwork = CreateArtwork((_, y) => y < 24 ? shades[y / 6] : accent);
        var palette = PanelColorFieldPolicy.Resolve(artwork, Colors.HotPink);

        Assert.IsFalse(palette.IsLightSurface);
        foreach (var color in new[] { palette.Orb1Core, palette.FieldMid, palette.FieldEnd, palette.LyricSung })
            Assert.IsTrue(OklchColor.HueDistance(dominantHue, OklchColor.FromColor(color).H) <= 18,
                $"Expected the stage to follow the broad region near {dominantHue}°, got {color}.");
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldMid) >= 4.5);
    }

    [TestMethod]
    public void TwoAdjacentPigments_ShiftTheTonalLightTowardTheNeighbor()
    {
        var rose = new OklchColor(0.61, 0.13, 354).ToColor();
        var coral = new OklchColor(0.61, 0.13, 17).ToColor();
        var palette = PanelColorFieldPolicy.Resolve(CreateArtwork((x, y) => x < 24 ? rose : coral), Colors.Tan);
        AssertSameHue(rose, palette.Orb1Core);
        double mixed = OklchColor.FromColor(palette.Orb2Core).H;
        Assert.IsTrue(OklchColor.HueDistance(354, mixed) is > 2 and < 15);
        Assert.IsTrue(OklchColor.HueDistance(17, mixed) < OklchColor.HueDistance(17, 354));
        Assert.IsTrue(palette.AccentCenter is { X: > 0.75 });
    }

    [TestMethod]
    public void SmallColoredInscriptionOnGray_TintsTheLyricsAndPreservesTheGraphiteField()
    {
        var ink = Rgb(0x407F94);
        var photo = CreateArtwork((x, y) => x < 4 && y >= 7 && y < 15 ? ink : Rgb(0x484848));
        var palette = PanelColorFieldPolicy.Resolve(photo, Colors.Tan);
        var accent = OklchColor.FromColor(palette.LyricSung);
        AssertSameHue(ink, palette.LyricSung);
        Assert.IsTrue(OklchColor.FromColor(palette.FieldStart).C < 0.02);
        Assert.IsTrue(OklchColor.FromColor(palette.Orb1Core).C < 0.4 * accent.C);
        Assert.IsTrue(palette.AccentCenter is { X: < 0.12, Y: > 0.20 and < 0.45 });
    }

    [TestMethod]
    public void MonochromePhoto_IgnoresTransparentColorAndIsolatedPrintDots()
    {
        var dots = Rgb(0xF200F2);
        var photo = CreateArtwork((x, y) => x < 3 ? Color.FromArgb(0, 8, 255, 92)
            : x % 4 == 2 && y % 4 == 2 ? dots : x + y < 35 ? Rgb(0x303030) : Rgb(0x686868));
        var palette = PanelColorFieldPolicy.Resolve(photo, Colors.Tan);
        Assert.IsFalse(palette.IsLightSurface);
        foreach (var color in new[] { palette.FieldStart, palette.FieldMid, palette.FieldEnd,
                     palette.Orb1Core, palette.Orb2Core, palette.Orb3Core })
        {
            Assert.AreEqual(color.R, color.B);
            Assert.AreEqual(color.R, color.G);
        }
        Assert.IsNull(palette.AccentCenter);
        Assert.IsNull(palette.ReflectionCenter);
    }

    private static void AssertSameHue(Color source, Color actual) =>
        Assert.IsTrue(OklchColor.HueDistance(OklchColor.FromColor(source).H, OklchColor.FromColor(actual).H) < 7,
            $"Source {source} gave {actual}.");

    [DataTestMethod]
    [DataRow(0)]
    [DataRow(18)]
    [DataRow(32)]
    public void PaleCoverWithFaintBlueInkAndSparseSkinTones_RetainsPaperAndCoolInk(int warmPixels)
    {
        const int side = 36;
        byte[] pixels = new byte[side * side * 4];
        for (int i = 0; i < side * side; i++)
        {
            var color = i < 80 ? Color.FromRgb(0xC5, 0xD0, 0xDD)
                : i >= side * side - warmPixels ? Color.FromRgb(0xDD, 0xB9, 0xA1)
                : Color.FromRgb(0xF5, 0xF5, 0xF6);
            pixels[i * 4] = color.B;
            pixels[i * 4 + 1] = color.G;
            pixels[i * 4 + 2] = color.R;
            pixels[i * 4 + 3] = 255;
        }

        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
        bitmap.Freeze();
        var palette = PanelColorFieldPolicy.Resolve(bitmap, Colors.Tan);
        Assert.IsTrue(palette.IsLightSurface);
        Assert.IsTrue(palette.FieldMid.B >= palette.FieldMid.R + 6);
        Assert.IsTrue(palette.FieldMid.R < 205);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldEnd) >= 7);
    }

    [DataTestMethod]
    [DataRow(0xF2ECE1, true)]
    [DataRow(0xF2F2F2, false)]
    public void PlainPaperCover_PreservesTheWarmthOfItsOwnStock(int rgb, bool warm)
    {
        const int side = 36;
        int pixel = unchecked((int)0xFF000000) | rgb;
        var pixels = new int[side * side];
        Array.Fill(pixels, pixel);
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
        bitmap.Freeze();

        var palette = PanelColorFieldPolicy.Resolve(bitmap, Colors.SteelBlue);
        Assert.IsTrue(palette.IsLightSurface);
        if (warm)
            Assert.IsTrue(palette.FieldMid.R > palette.FieldMid.B + 5);
        else
            Assert.IsTrue(Math.Abs(palette.FieldMid.R - palette.FieldMid.B) <= 1);
    }

    [TestMethod]
    public void WarmSkinTerracottaDarkCover_RestrainsSaturationToVelvetUmberInsteadOfMuddyOrange()
    {
        var skinOrange = Color.FromRgb(0xBA, 0x74, 0x4A);
        var palette = PanelColorFieldPolicy.BuildFromColor(skinOrange, Color.FromRgb(0x3C, 0x8A, 0x44), isLightCover: false, isChromatic: true, dominanceRatio: 0.45);

        Assert.IsFalse(palette.IsLightSurface);
        int chromaSpread = Math.Max(palette.FieldMid.R, Math.Max(palette.FieldMid.G, palette.FieldMid.B)) -
                           Math.Min(palette.FieldMid.R, Math.Min(palette.FieldMid.G, palette.FieldMid.B));
        Assert.IsTrue(chromaSpread <= 34, $"Expected restrained smoked umber field without muddy rust saturation, spread={chromaSpread} ({palette.FieldMid})");
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldStart) >= 9.0);
    }

    [DataTestMethod]
    [DataRow(0x78E531)]
    [DataRow(0xED7737)]
    public void FocusPaletteMutesVividAlbumInkAndRailWhileKeepingTheirHueAndContrast(int pigment)
    {
        var artwork = CreateArtwork(pigment);
        var original = PanelColorFieldPolicy.Resolve(artwork, Colors.Gray);
        var focus = PanelColorFieldPolicy.Soften(original);
        var originalInk = OklchColor.FromColor(original.LyricSung);
        var focusInk = OklchColor.FromColor(focus.LyricSung);
        Assert.IsFalse(focus.IsLightSurface);
        Assert.IsTrue(focusInk.C < originalInk.C * 0.62);
        Assert.IsTrue(OklchColor.HueDistance(originalInk.H, focusInk.H) < 5);
        Assert.IsTrue(OklchColor.FromColor(focus.LyricPeak).L < OklchColor.FromColor(original.LyricPeak).L);
        Assert.IsTrue(focus.LyricHalo.A < original.LyricHalo.A);
        Assert.AreEqual(original, PanelColorFieldPolicy.Resolve(artwork, Colors.Gray));

        Color[] surfaces = [focus.FieldStart, focus.FieldMid, focus.FieldEnd, focus.Orb1Core, focus.Orb2Core, focus.Orb3Core];
        foreach (var ink in new[] { focus.LyricSung, focus.LyricPeak, focus.LyricUnsung, focus.LyricContext })
        {
            double contrast = surfaces.Min(bg => PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(ink, bg), bg));
            Assert.IsTrue(contrast >= 4.5, $"Expected readable {ink} on the focused field for #{pigment:X6}, got {contrast:F2}:1");
        }

        foreach (bool dark in new[] { true, false })
        {
            var rawRail = CapsuleGlowPolicy.ResolveProgressRailPalette(Rgb(pigment), null, dark);
            var rail = CapsuleGlowPolicy.ResolveProgressRailPalette(Rgb(pigment), null, dark, useFocusPalette: true);
            var track = CompositeOver(rail.TrackStart, Rgb(dark ? 0x171921 : 0xEDF1F6));
            var contrast = PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(rail.Body, track), track);
            Assert.AreEqual(rawRail.Body.A, rail.Body.A);
            Assert.IsTrue(rail.GlowEnd.A < rawRail.GlowEnd.A);
            Assert.IsTrue(OklchColor.FromColor(rail.Body).C < OklchColor.FromColor(rawRail.Body).C);
            Assert.IsTrue(contrast >= 3, $"Expected readable progress for #{pigment:X6}, got {contrast:F2}:1");
            Console.WriteLine($"#{pigment:X6} {(dark ? "dark" : "light")} rail {rawRail.Body} -> {rail.Body}, contrast {contrast:F2}:1");
        }
        Console.WriteLine($"#{pigment:X6} lyric {original.LyricSung} -> {focus.LyricSung}, OKLCH C {originalInk.C:F3} -> {focusInk.C:F3}");
    }

    [TestMethod]
    public void FocusPaletteKeepsPaleSleevesAndUncoloredFallbackReadable()
    {
        var paper = PanelColorFieldPolicy.Soften(PanelColorFieldPolicy.Resolve(CreateArtwork(0xF2ECE1), Colors.Gray));
        Assert.IsTrue(paper.IsLightSurface);
        Assert.IsTrue(paper.FieldMid.R > paper.FieldMid.B);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(paper.LyricUnsung, paper.FieldEnd), paper.FieldEnd) >= 4.5);

        var noCover = PanelColorFieldPolicy.Soften(PanelColorFieldPolicy.Resolve(null, Colors.Gray));
        Assert.IsFalse(noCover.IsLightSurface);
        Assert.AreEqual(Colors.White, noCover.LyricSung);
        Assert.AreEqual(Colors.White, noCover.DockInkStrong);
    }

    [TestMethod]
    public void MissingArtworkStandbyStage_UsesDeepObsidianFieldAlignedWithSleeveAndHighContrast()
    {
        var standby = PanelColorFieldPolicy.Resolve(null, Color.FromRgb(0xB8, 0xBE, 0xC6));
        Assert.IsFalse(standby.IsLightSurface);

        // Deep obsidian tonal range matching StandbySleeveArt (avoiding chalky mid-gray split cliffs)
        Assert.IsTrue(OklchColor.FromColor(standby.FieldMid).L is >= 0.19 and <= 0.25,
            $"Expected deep velvet standby ground, got {standby.FieldMid}.");
        Assert.IsTrue(OklchColor.FromColor(standby.Orb1Core).L <= 0.34,
            $"Expected restrained obsidian keylight instead of washed-out gray orb, got {standby.Orb1Core}.");

        // Strong WCAG contrast across all primary surfaces and the translucent Play/Pause disc
        foreach (var surface in new[] { standby.FieldStart, standby.FieldMid, standby.FieldEnd, standby.Orb1Core, standby.Orb2Core })
        {
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(standby.LyricSung, surface) >= 12.0);
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(standby.LyricUnsung, surface), surface) >= 4.5);
        }

        var playDiscOnField = CompositeOver(standby.OrbButtonStart, standby.FieldMid);
        Assert.IsTrue(standby.OrbButtonStart.A <= 0x38);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(standby.OrbButtonInk, playDiscOnField) >= 9.0);

        // Melody palette derived from standby stage maintains clear luminous contrast
        var melody = PanelMelodyPolicy.ResolveMelodyPalette(standby);
        Assert.IsFalse(melody.IsLightSurface);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(melody.MelodicTone, standby.FieldMid) >= 4.6);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(melody.PeakTone, standby.FieldMid) >= 6.2);
    }

    [TestMethod]
    public void MutedBlueVioletCover_StaysAtmosphericInsteadOfElectricCobalt()
    {
        // Dusty moonlit fog-blue sleeve (#5C699B, OKLCH C≈0.080, cRel≈0.31) must project to a restrained
        // slate-indigo field matching the artwork rather than exploding into electric cobalt (#0B0172).
        var mistyBlue = Rgb(0x5C699B);
        var palette = PanelColorFieldPolicy.Resolve(CreateArtwork(0x5C699B), Colors.SlateBlue);

        Assert.IsFalse(palette.IsLightSurface);
        var mid = OklchColor.FromColor(palette.FieldMid);
        var source = OklchColor.FromColor(mistyBlue);
        Assert.IsTrue(OklchColor.HueDistance(source.H, mid.H) < 7, $"Expected matching hue, got {palette.FieldMid}.");
        Assert.IsTrue(mid.C <= 0.085, $"Expected atmospheric muted chroma on dark stage, got C={mid.C:F3} ({palette.FieldMid}).");
        Assert.IsTrue(palette.FieldMid.G >= 18, $"Expected balanced slate-blue without collapsed green channel, got {palette.FieldMid}.");
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldMid) >= 6.0);
    }

    [TestMethod]
    public void FullHueWheel_KeepsBalancedDarkStageChromaAndBrighterSungThanUnsungLyrics()
    {
        // Sample 12 evenly spaced vivid pigments around the 360-degree OKLCH wheel at BOTH
        // dark nocturnal cover lightness (L=0.32) and bright daylight cover lightness (L=0.60).
        foreach (double coverL in new[] { 0.32, 0.60 })
        {
            for (int hue = 15; hue < 360; hue += 30)
            {
                double c = OklchColor.MaxSrgbChroma(coverL, hue) * 0.80;
                var seed = new OklchColor(coverL, c, hue).ToColor();
                var palette = PanelColorFieldPolicy.Resolve(CreateArtwork((seed.R << 16) | (seed.G << 8) | seed.B), Colors.Gray);

                Assert.IsFalse(palette.IsLightSurface, $"Vivid hue {hue}° (L={coverL:F2}) should project onto a chromatic stage.");
                var mid = OklchColor.FromColor(palette.FieldMid);
                var sung = OklchColor.FromColor(palette.LyricSung);
                var unsungComposite = CompositeOver(palette.LyricUnsung, palette.FieldMid);
                var unsungOk = OklchColor.FromColor(unsungComposite);

                double maxC = coverL < 0.45 ? 0.105 : 0.135;
                Assert.IsTrue(mid.C <= maxC, $"Hue {hue}° (L={coverL:F2}) over-saturated stage: C={mid.C:F3} ({palette.FieldMid}).");
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.Orb2Core) >= 5.0,
                    $"Hue {hue}° (L={coverL:F2}) sung lyric contrast too low on Orb2Core.");
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldMid) >= 5.8,
                    $"Hue {hue}° (L={coverL:F2}) sung lyric contrast too low on FieldMid.");
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(unsungComposite, palette.FieldMid) >= 4.5,
                    $"Hue {hue}° (L={coverL:F2}) unsung lyric contrast too low on FieldMid.");
                Assert.IsTrue(sung.L > unsungOk.L + 0.06,
                    $"Hue {hue}° (L={coverL:F2}) sung lyric (L={sung.L:F2}) should read clearly brighter than unsung mist (L={unsungOk.L:F2}).");
            }
        }
    }

    [TestMethod]
    public void BrightCeruleanCover_LiftsLuminousStageHarmoniouslyWhileDarkNavyStaysDeep()
    {
        // Bright daylight cerulean sky cover (e.g. Fiji Blue - It Takes Two, #127CB7) vs deep midnight navy (#102840).
        var brightSky = PanelColorFieldPolicy.Resolve(CreateArtwork(0x127CB7), Colors.SteelBlue);
        var darkNavy = PanelColorFieldPolicy.Resolve(CreateArtwork(0x102840), Colors.SteelBlue);

        Assert.IsFalse(brightSky.IsLightSurface);
        Assert.IsFalse(darkNavy.IsLightSurface);

        double brightMidL = OklchColor.FromColor(brightSky.FieldMid).L;
        double brightStartL = OklchColor.FromColor(brightSky.FieldStart).L;
        double brightOrbL = OklchColor.FromColor(brightSky.Orb2Core).L;
        double darkMidL = OklchColor.FromColor(darkNavy.FieldMid).L;

        Assert.IsTrue(brightMidL >= 0.39, $"Bright cerulean cover should lift FieldMid to luminous azure, got L={brightMidL:F3} ({brightSky.FieldMid}).");
        Assert.IsTrue(brightStartL >= 0.30, $"Bright cerulean cover should lift FieldStart to avoid a black seam corner, got L={brightStartL:F3} ({brightSky.FieldStart}).");
        Assert.IsTrue(brightOrbL >= 0.44, $"Bright cerulean cover should lift Orb2Core near sky tone, got L={brightOrbL:F3} ({brightSky.Orb2Core}).");
        Assert.IsTrue(darkMidL <= 0.28, $"Dark midnight navy cover should stay deep nocturnal velvet, got L={darkMidL:F3} ({darkNavy.FieldMid}).");
        Assert.IsTrue(OklchColor.FromColor(darkNavy.LyricSung).C >= 0.09, "Dark nocturnal cover should retain jewel-rich sung lyric tint.");
        Assert.IsTrue(brightMidL - darkMidL >= 0.12, $"Expected clear tonal separation between bright sky and dark night covers (deltaL={brightMidL - darkMidL:F3}).");

        // Both stages must preserve WCAG readability across lyrics and dock controls.
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(brightSky.LyricSung, brightSky.FieldMid) >= 6.0);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(brightSky.LyricUnsung, brightSky.Orb2Core), brightSky.Orb2Core) >= 4.5);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(brightSky.DockInk, brightSky.FieldEnd), brightSky.FieldEnd) >= 8.0);
    }

    [TestMethod]
    public void DarkCoverWithSmallBrightAccent_StaysNocturnalWithoutFalseBrightening()
    {
        // Mostly dark night studio (#141820, ~85%) with one bright cerulean neon rectangle (~15%).
        var cover = CreateArtwork((x, y) => (x >= 10 && x < 24 && y >= 10 && y < 24) ? Rgb(0x16, 0x8C, 0xD8) : Rgb(0x14, 0x18, 0x20));
        var palette = PanelColorFieldPolicy.Resolve(cover, Colors.SteelBlue);

        Assert.IsFalse(palette.IsLightSurface);
        double midL = OklchColor.FromColor(palette.FieldMid).L;
        Assert.IsTrue(midL <= 0.30, $"Dark photo with a small bright sign should remain nocturnal, got L={midL:F3} ({palette.FieldMid}).");
    }

    [DataTestMethod]
    [DataRow(0xB4DBF4)] // airy baby-blue sky pastel
    [DataRow(0xF2D2DC)] // soft blush rose pastel
    public void HighKeyAiryPastelCover_ProjectsOntoTintedGalleryPaperWithMatchingInk(int rgb)
    {
        var palette = PanelColorFieldPolicy.Resolve(CreateArtwork(rgb), Colors.Gray);
        Assert.IsTrue(palette.IsLightSurface, $"High-key airy pastel #{rgb:X6} should project onto light pastel paper.");
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldEnd) >= 8.0);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(palette.LyricUnsung, palette.FieldEnd), palette.FieldEnd) >= 4.5);
    }

    [TestMethod]
    public void SunlitAlabasterWithFocalTerracottaObject_StaysLightPaperWithAccentAndHighUnsungContrast()
    {
        // Simulates sunlit plaster gallery photography (e.g. album-alabaster.jpg):
        // ~84% warm alabaster wall & travertine stone (luma 0.68-0.88) + ~14% matte terracotta vase.
        var cover = CreateArtwork((x, y) =>
        {
            if (x >= 20 && x <= 30 && y >= 21 && y <= 33) return Rgb(0xB8, 0x82, 0x5A); // terracotta vase
            if (x >= 26 && y < 12) return Rgb(0xE8, 0xE3, 0xDA); // bright sunlit plaster
            if (y >= 26) return Rgb(0xC9, 0xBE, 0xAE); // warm shaded travertine stone
            return Rgb(0xD8, 0xD2, 0xC7); // soft warm wall
        });

        var palette = PanelColorFieldPolicy.Resolve(cover, Colors.Tan);
        Assert.IsTrue(palette.IsLightSurface, "Sunlit alabaster gallery cover should stay on a light paper surface.");
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(palette.LyricSung, palette.FieldEnd) >= 8.5);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(CompositeOver(palette.LyricUnsung, palette.FieldEnd), palette.FieldEnd) >= 4.5);
    }

    [TestMethod]
    public void PortraitWithCoolBackdrop_FollowsEnvironmentInsteadOfCentralSkinTone()
    {
        // Central portrait skin (~32%) framed by cool dusk-teal perimeter backdrop (~68%).
        var cover = CreateArtwork((x, y) =>
        {
            bool centerFace = x >= 11 && x <= 24 && y >= 8 && y <= 25;
            return centerFace ? Rgb(0xC8, 0x8E, 0x6B) : Rgb(0x3B, 0x6F, 0x7A);
        });

        var palette = PanelColorFieldPolicy.Resolve(cover, Colors.Gray);
        Assert.IsFalse(palette.IsLightSurface);
        Assert.IsTrue(palette.FieldMid.B > palette.FieldMid.R && palette.FieldMid.G > palette.FieldMid.R,
            $"Expected cool teal atmosphere from backdrop rather than central skin brown, got {palette.FieldMid}.");
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    private static BitmapSource CreateArtwork(int dominant, int? secondary = null, int? tertiary = null)
    {
        return CreateArtwork((x, y) => Rgb(y < 27 ? dominant
            : y < 32 ? secondary ?? dominant : tertiary ?? secondary ?? dominant));
    }

    private static BitmapSource CreateArtwork(Func<int, int, Color> select)
    {
        const int side = 36;
        var pixels = new int[side * side];
        for (int i = 0; i < pixels.Length; i++)
        {
            var c = select(i % side, i / side);
            pixels[i] = c.A << 24 | c.R << 16 | c.G << 8 | c.B;
        }
        var bitmap = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Color CompositeOver(Color fg, Color bg)
    {
        double a = fg.A / 255.0;
        return Color.FromRgb(
            (byte)Math.Round(fg.R * a + bg.R * (1 - a)),
            (byte)Math.Round(fg.G * a + bg.G * (1 - a)),
            (byte)Math.Round(fg.B * a + bg.B * (1 - a)));
    }
}
