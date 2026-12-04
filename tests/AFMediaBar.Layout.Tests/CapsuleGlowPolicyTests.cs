using System.Windows;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 胶囊发光策略单元测试：验证在播放、暂停、悬停与深浅主题下光效参数的合理性与层级关系。
/// Unit tests for CapsuleGlowPolicy: verifies glow opacity, border tints, and gradient stops across states.
/// </summary>
[TestClass]
public sealed class CapsuleGlowPolicyTests
{
    private static readonly Color SampleAccent = Color.FromRgb(0x4A, 0x90, 0xE2);

    [TestMethod]
    public void Disconnected_ReturnsZeroOpacityAndTransparent()
    {
        var opacity = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: false, isPlaying: true, isHovered: true, isDarkTheme: true);
        var border = CapsuleGlowPolicy.ResolveBorderColor(isConnected: false, isPlaying: true, isHovered: true, isDarkTheme: true);
        var bg = CapsuleGlowPolicy.ResolveBackgroundColor(isConnected: false, isPlaying: true, isHovered: true, isDarkTheme: true);

        Assert.AreEqual(0.0, opacity, 0.001);
        Assert.AreEqual(Colors.Transparent, border);
        Assert.AreEqual(Colors.Transparent, bg);
    }

    [TestMethod]
    public void PlayingRest_GlowIsClearlyVisible_AndHigherThanPaused()
    {
        var playingRestGlow = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: true, isPlaying: true, isHovered: false, isDarkTheme: true);
        var pausedRestGlow = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: true, isPlaying: false, isHovered: false, isDarkTheme: true);

        // 播放中静置必须有明确充足的发光度（>= 0.70），且显著高于暂停休眠态
        Assert.IsTrue(playingRestGlow >= 0.70, $"Playing rest glow ({playingRestGlow}) must be >= 0.70 for clear visibility");
        Assert.IsTrue(playingRestGlow > pausedRestGlow * 3.0, "Playing glow should be much more luminous than paused glow");
    }

    [TestMethod]
    public void PlayingHover_BloomsToMaximumOpacity()
    {
        var playingHover = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: true, isPlaying: true, isHovered: true, isDarkTheme: true);
        var playingRest = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: true, isPlaying: true, isHovered: false, isDarkTheme: true);

        Assert.AreEqual(1.0, playingHover, 0.001);
        Assert.IsTrue(playingHover > playingRest);
    }

    [TestMethod]
    public void PausedRest_IsSubtleEmber_LowerThanPlaying()
    {
        var pausedRest = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: true, isPlaying: false, isHovered: false, isDarkTheme: true);

        // 暂停静置应当是克制低调的余烬（<= 0.25），不抢视觉中心
        Assert.IsTrue(pausedRest <= 0.25);
        Assert.IsTrue(pausedRest > 0.05);
    }

    [TestMethod]
    public void PausedHover_ProvidesInteractiveFeedback()
    {
        var pausedHover = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: true, isPlaying: false, isHovered: true, isDarkTheme: true);
        var pausedRest = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: true, isPlaying: false, isHovered: false, isDarkTheme: true);

        Assert.IsTrue(pausedHover > pausedRest);
        Assert.IsTrue(pausedHover >= 0.45);
    }

    [TestMethod]
    public void LightTheme_ScalesOpacityDown()
    {
        var darkPlaying = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: true, isPlaying: true, isHovered: false, isDarkTheme: true);
        var lightPlaying = CapsuleGlowPolicy.ResolveGlowOpacity(isConnected: true, isPlaying: true, isHovered: false, isDarkTheme: false);

        Assert.IsTrue(lightPlaying < darkPlaying);
        Assert.AreEqual(darkPlaying * CapsuleGlowPolicy.LightThemeScale, lightPlaying, 0.001);
    }

    [TestMethod]
    public void ResolveGradientStops_FollowsNaturalOpticalFalloff()
    {
        var (start, bloom, mid, end) = CapsuleGlowPolicy.ResolveGradientStops(SampleAccent, isDarkTheme: true);

        // 起始端点（唱片侧）通透柔和（约 24% 不透明度）
        Assert.IsTrue(start.A > bloom.A, "Core start should be more radiant than bloom");
        // 光晕向右平滑衰减
        Assert.IsTrue(bloom.A > mid.A, "Bloom should decay into subtle mid mist");
        Assert.IsTrue(mid.A >= end.A, "Mid mist should be >= end clear tail");
        // 尾部为轻微余韵
        Assert.IsTrue(end.A <= 0x15, "End should fade smoothly into transparent glass");
        // RGB 色相必须与采样主色一致
        Assert.AreEqual(SampleAccent.R, start.R);
        Assert.AreEqual(SampleAccent.G, start.G);
        Assert.AreEqual(SampleAccent.B, start.B);
    }

    [TestMethod]
    public void ResolveBackgroundColor_PreservesGoodContrast()
    {
        var darkPlayingBg = CapsuleGlowPolicy.ResolveBackgroundColor(isConnected: true, isPlaying: true, isHovered: false, isDarkTheme: true);
        var darkPausedBg = CapsuleGlowPolicy.ResolveBackgroundColor(isConnected: true, isPlaying: false, isHovered: false, isDarkTheme: true);

        Assert.IsTrue(darkPlayingBg.A > 0);
        Assert.IsTrue(darkPausedBg.A > 0);
    }

    [TestMethod]
    public void ResolveInnerCornerRadius_MatchesConcentricGeometry()
    {
        var outerRadius = new CornerRadius(30);
        var innerRadius = CapsuleGlowPolicy.ResolveInnerCornerRadius(outerRadius, borderThickness: 1.0);

        Assert.AreEqual(29.0, innerRadius.TopLeft);
        Assert.AreEqual(29.0, innerRadius.TopRight);
        Assert.AreEqual(29.0, innerRadius.BottomRight);
        Assert.AreEqual(29.0, innerRadius.BottomLeft);

        var zeroRadius = new CornerRadius(0);
        var innerZero = CapsuleGlowPolicy.ResolveInnerCornerRadius(zeroRadius, borderThickness: 1.0);
        Assert.AreEqual(0.0, innerZero.TopLeft);
    }

    [TestMethod]
    public void ResolveLuminousAccent_LiftsDarkAndLowSaturationColors()
    {
        // 1. 测试过暗颜色（深酒红：Luma ~ 33）
        var darkBurgundy = Color.FromRgb(0x4A, 0x0E, 0x18);
        var luminous = CapsuleGlowPolicy.ResolveLuminousAccent(darkBurgundy);
        double luma = 0.299 * luminous.R + 0.587 * luminous.G + 0.114 * luminous.B;
        Assert.IsTrue(luma >= 80.0, $"Luma ({luma}) should be boosted above 80 for dark colors");
        Assert.IsTrue(luminous.R > darkBurgundy.R, "Red component should be boosted");

        // 2. 测试极暗近黑纯灰
        var pitchBlack = Color.FromRgb(0x0A, 0x0A, 0x0A);
        var moonlit = CapsuleGlowPolicy.ResolveLuminousAccent(pitchBlack);
        Assert.IsTrue(moonlit.R >= 105, "Should inject elegant silver-blue moonlit tone instead of pitch black");

        // 3. 测试原本明亮的颜色保持原样
        var brightColor = Color.FromRgb(0x4A, 0x90, 0xE2);
        var untouched = CapsuleGlowPolicy.ResolveLuminousAccent(brightColor);
        Assert.AreEqual(brightColor.R, untouched.R);
        Assert.AreEqual(brightColor.G, untouched.G);
        Assert.AreEqual(brightColor.B, untouched.B);
    }

    [TestMethod]
    public void ResolveAuroraGradientStops_FollowsRadialNebulaFalloff()
    {
        var (core, bloom, edge, fade) = CapsuleGlowPolicy.ResolveAuroraGradientStops(SampleAccent, isDarkTheme: true);

        // 核心最透亮（深色约 0x55），边缘漫溢，过渡微弱，尾端完全隐去为 0
        Assert.IsTrue(core.A > bloom.A);
        Assert.IsTrue(bloom.A > edge.A);
        Assert.IsTrue(edge.A > fade.A);
        Assert.AreEqual(0x00, fade.A);
        Assert.IsTrue(core.A >= 0x50);

        // 浅色主题透明度折减
        var (lightCore, _, _, _) = CapsuleGlowPolicy.ResolveAuroraGradientStops(SampleAccent, isDarkTheme: false);
        Assert.IsTrue(lightCore.A < core.A);
    }

    [TestMethod]
    public void ResolveBorderGradientStops_KeepsAVisibleNeutralEdgeAcrossBothThemes()
    {
        foreach (bool dark in new[] { true, false })
        {
            var resting = CapsuleGlowPolicy.ResolveBorderGradientStops(true, true, false, dark);
            var paused = CapsuleGlowPolicy.ResolveBorderGradientStops(true, false, false, dark);
            var hovered = CapsuleGlowPolicy.ResolveBorderGradientStops(true, true, true, dark);
            Assert.IsTrue(hovered.Start.A > resting.Start.A && resting.Start.A > paused.Start.A);
            foreach (var stops in new[] { resting, paused, hovered })
            {
                Assert.IsTrue(stops.Start.A > stops.Mid.A && stops.Mid.A > stops.End.A && stops.End.A > 0);
                foreach (Color color in new[] { stops.Start, stops.Mid, stops.End })
                {
                    Assert.AreEqual(color.R, color.G);
                    Assert.AreEqual(color.R, color.B);
                    Assert.IsTrue(dark ? color.R > 200 : color.R < 80);
                }
            }
            var disconnected = CapsuleGlowPolicy.ResolveBorderGradientStops(false, true, true, dark);
            Assert.AreEqual((Colors.Transparent, Colors.Transparent, Colors.Transparent), disconnected);
        }
    }

    [TestMethod]
    public void ResolveProgressRailPalette_ProvidesLuminousProgressionAndThemeContrastTracks()
    {
        var dark = CapsuleGlowPolicy.ResolveProgressRailPalette(SampleAccent, isDarkTheme: true);
        var light = CapsuleGlowPolicy.ResolveProgressRailPalette(SampleAccent, isDarkTheme: false);

        Assert.IsTrue(dark.Tail.A < dark.Body.A && dark.Body.A < dark.Tip.A,
            "Dark progress rail should brighten smoothly from tail to leading tip.");
        Assert.IsTrue(light.Tail.A < light.Body.A && light.Body.A < light.Tip.A,
            "Light progress rail should brighten smoothly from tail to leading tip.");
        Assert.AreEqual(255, dark.Track.R, "Dark theme track should use soft white translucency.");
        Assert.IsTrue(light.Track.R < 80 && light.Track.A >= 0x16,
            "Light theme track must use dark slate translucency so the groove stays visible on bright taskbars.");
        Assert.IsTrue(light.Body.R < dark.Body.R, "Light theme fill should deepen for readability on bright glass.");
        foreach (var accent in new[] { SampleAccent, Colors.Gray, Colors.Yellow, Colors.Indigo, Colors.Olive, Colors.Firebrick })
        {
            foreach (bool isDark in new[] { true, false })
            {
                var rail = CapsuleGlowPolicy.ResolveProgressRailPalette(accent, isDark);
                var surface = isDark ? Color.FromRgb(23,25,33) : Color.FromRgb(237,241,246);
                var track = Composite(rail.Track, surface);
                Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(Composite(rail.Body, track), track) >= 3,
                    $"The rendered body must stand apart from its track for {accent} on {(isDark ? "dark" : "light")} glass.");
            }
        }

        var fullDark = CapsuleGlowPolicy.ResolveProgressRailPalette(SampleAccent, null, isDarkTheme: true);
        Assert.IsTrue(fullDark.RimEnd.A > fullDark.RimStart.A, "Rim highlight should intensify gently toward the moving tip.");
        Assert.IsTrue(fullDark.GlowEnd.A > fullDark.GlowStart.A, "Outer glow halo should strengthen toward the leading edge.");
    }

    [TestMethod]
    public void ResolveProgressRailOpacity_CalmsWhenPausedAndWakesOnHoverOrPlayback()
    {
        var playing = CapsuleGlowPolicy.ResolveProgressRailOpacity(isPlaying: true, isHovered: false);
        var pausedHover = CapsuleGlowPolicy.ResolveProgressRailOpacity(isPlaying: false, isHovered: true);
        var pausedRest = CapsuleGlowPolicy.ResolveProgressRailOpacity(isPlaying: false, isHovered: false);

        Assert.AreEqual(1.0, playing, 0.001);
        Assert.IsTrue(pausedRest < pausedHover && pausedHover < playing);
        Assert.IsTrue(pausedRest >= 0.55);

        var glowPlay = CapsuleGlowPolicy.ResolveProgressRailGlowOpacity(isPlaying: true, isHovered: false, isDarkTheme: true);
        var glowHover = CapsuleGlowPolicy.ResolveProgressRailGlowOpacity(isPlaying: true, isHovered: true, isDarkTheme: true);
        var glowPaused = CapsuleGlowPolicy.ResolveProgressRailGlowOpacity(isPlaying: false, isHovered: false, isDarkTheme: true);
        var glowLight = CapsuleGlowPolicy.ResolveProgressRailGlowOpacity(isPlaying: true, isHovered: false, isDarkTheme: false);
        Assert.IsTrue(glowPaused < glowPlay && glowPlay < glowHover);
        Assert.IsTrue(glowLight < glowPlay);
    }

    [TestMethod]
    public void ExtractArtworkProgressColors_KeepsTheDominantHueAcrossTheRail()
    {
        static System.Windows.Media.Imaging.BitmapSource MakeCover(Func<int, int, Color> pixel)
        {
            const int side = 32;
            var data = new byte[side * side * 4];
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    var c = pixel(x, y);
                    int i = (y * side + x) * 4;
                    data[i] = c.B;
                    data[i + 1] = c.G;
                    data[i + 2] = c.R;
                    data[i + 3] = c.A;
                }
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, data, side * 4);
            bmp.Freeze();
            return bmp;
        }

        // Dual-tone sunset cover: deep indigo sky + warm amber horizon
        var dualCover = MakeCover((x, y) => y < 18 ? Color.FromRgb(0x28, 0x48, 0xB8) : Color.FromRgb(0xE8, 0x90, 0x38));
        var dual = CapsuleGlowPolicy.ExtractArtworkProgressColors(dualCover);
        Assert.IsNotNull(dual);
        Assert.IsTrue(dual.Value.IsChromatic);
        Assert.AreEqual(dual.Value.Primary, dual.Value.Secondary, "Opposing album hues must not split the rail in two.");
        var blue = Color.FromRgb(42,74,160);
        var solid = CapsuleGlowPolicy.ExtractArtworkProgressColors(MakeCover((_, _) => blue));
        Assert.AreEqual(blue, solid!.Value.Primary);
        Assert.AreEqual(blue, solid.Value.Secondary, "A single-color sleeve keeps its own hue through the leading edge.");

        var nearby = CapsuleGlowPolicy.ExtractArtworkProgressColors(MakeCover((x,y) =>
            y < 18 ? Color.FromRgb(35,149,170) : Color.FromRgb(34,80,170)));
        Assert.AreNotEqual(nearby!.Value.Primary, nearby.Value.Secondary, "Related hues can tint the tip.");
        var badge = CapsuleGlowPolicy.ExtractArtworkProgressColors(MakeCover((x,y) =>
            x < 5 && y < 5 ? Colors.HotPink : Colors.LightGray));
        Assert.IsFalse(badge!.Value.IsChromatic, "A small printed badge must not color an otherwise gray rail.");

        // Monochrome gray cover must stay achromatic platinum-silver instead of inventing fake hue
        var bwCover = MakeCover((x, y) => Color.FromRgb(0x64, 0x64, 0x64));
        var bw = CapsuleGlowPolicy.ExtractArtworkProgressColors(bwCover);
        Assert.IsNotNull(bw);
        Assert.IsFalse(bw.Value.IsChromatic);
        var bwRail = CapsuleGlowPolicy.ResolveProgressRailPalette(bw.Value.Primary, bw.Value.Secondary, isDarkTheme: true, isChromatic: bw.Value.IsChromatic);
        Assert.IsTrue(Math.Abs(bwRail.Body.R - bwRail.Body.B) <= 6, "B&W cover rail must stay neutral platinum-silver.");
        Assert.IsTrue(bwRail.Tip.R > bwRail.Body.R && bwRail.Body.R > bwRail.Tail.R);

        // Muddy brown cover should lift cleanly to readable warm champagne-amber on dark glass
        var darkGlass = Color.FromRgb(0x16, 0x19, 0x22);
        var muddyRail = CapsuleGlowPolicy.ResolveProgressRailPalette(Color.FromRgb(0x6B, 0x4C, 0x26), null, isDarkTheme: true);
        Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(muddyRail.Tip, darkGlass) >= 6.8,
            "Leading crest must maintain high readability even for dark muddy-brown covers.");
    }

    [TestMethod]
    public void UnifiedExtractor_RimAndProgressRailAgreeOnMonochromeAndChromaticCovers()
    {
        static System.Windows.Media.Imaging.BitmapSource MakeCover(Func<int, int, Color> pixel)
        {
            const int side = 32;
            var data = new byte[side * side * 4];
            for (int y = 0; y < side; y++)
                for (int x = 0; x < side; x++)
                {
                    var c = pixel(x, y);
                    int i = (y * side + x) * 4;
                    data[i] = c.B;
                    data[i + 1] = c.G;
                    data[i + 2] = c.R;
                    data[i + 3] = c.A;
                }
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, data, side * 4);
            bmp.Freeze();
            return bmp;
        }

        // B&W photo with minor JPEG chroma jitter (spread <= 9)
        var bwNoisy = MakeCover((x, y) =>
        {
            byte baseGray = (byte)(((x + y) % 5) * 35 + 40);
            int jitter = (x * 7 + y * 11) % 7 - 3;
            return Color.FromRgb(
                (byte)Math.Clamp(baseGray + jitter, 0, 255),
                baseGray,
                (byte)Math.Clamp(baseGray - jitter, 0, 255));
        });

        var panelPalette = PanelArtworkPalettePolicy.Resolve(bwNoisy);
        var ambient = PanelArtworkPalettePolicy.ResolveAmbient(panelPalette.Accent, isDarkTheme: true);
        var extracted = CapsuleGlowPolicy.ExtractArtworkProgressColors(bwNoisy);
        Assert.IsNotNull(extracted);
        Assert.IsFalse(extracted.Value.IsChromatic);
        Assert.IsTrue(Math.Abs(ambient.Primary.R - ambient.Primary.B) <= 6, $"Expected neutral rim for B&W cover, got {ambient.Primary}");

        var rail = CapsuleGlowPolicy.ResolveProgressRailPalette(extracted.Value.Primary, extracted.Value.Secondary, isDarkTheme: true, isChromatic: extracted.Value.IsChromatic);
        Assert.IsTrue(Math.Abs(rail.Body.R - rail.Body.B) <= 6, $"Expected neutral rail for B&W cover, got {rail.Body}");

        // B&W cover with small colored corner badge
        var bwBadge = MakeCover((x, y) => x < 4 && y < 4 ? Colors.DeepSkyBlue : Color.FromRgb(120, 120, 120));
        var badgeExtracted = CapsuleGlowPolicy.ExtractArtworkProgressColors(bwBadge);
        Assert.IsNotNull(badgeExtracted);
        Assert.IsFalse(badgeExtracted.Value.IsChromatic);
    }

    [TestMethod]
    public void ResolveLuminousAccent_PitchBlackLiftsToPureNeutralSilverNotBlueSlate()
    {
        var pitchBlack = Color.FromRgb(0x0A, 0x0A, 0x0A);
        var silver = CapsuleGlowPolicy.ResolveLuminousAccent(pitchBlack);
        Assert.IsTrue(silver.R >= 105);
        Assert.IsTrue(Math.Abs(silver.R - silver.B) <= 6, $"Expected neutral silver without blue-slate cast, got {silver}");
    }

    [TestMethod]
    public void ResolveSpectrumPalette_MonochromeStaysNeutralSilver()
    {
        foreach (bool isDark in new[] { true, false })
        {
            var (core, mid, edge) = CapsuleGlowPolicy.ResolveSpectrumPalette(Color.FromRgb(120, 120, 120), isChromatic: false, isDarkTheme: isDark);
            foreach (var c in new[] { core, mid, edge })
            {
                Assert.IsTrue(Math.Abs(c.R - c.B) <= 4 && Math.Abs(c.R - c.G) <= 4,
                    $"Expected neutral spectrum stop on {(isDark ? "dark" : "light")} glass, got {c}");
            }
        }
    }

    private static Color Composite(Color ink, Color background)
    {
        double alpha = ink.A / 255d;
        byte Channel(byte front, byte back) => (byte)Math.Round(front * alpha + back * (1 - alpha));
        return Color.FromRgb(Channel(ink.R,background.R), Channel(ink.G,background.G), Channel(ink.B,background.B));
    }
}
