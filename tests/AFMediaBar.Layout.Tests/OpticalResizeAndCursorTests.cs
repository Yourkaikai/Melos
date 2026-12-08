using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Appearance;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>
/// 光学玻璃缩放光效策略与 HiDPI 定制精密缩放光标单元测试：
/// 验证浅深两态彻底无平黑实线、渐变光丝两端全透明渐隐、光标像素桶映射、
/// STA 线程原生 Win32 逐像素透明光标生成与静态缓存复用。
/// Unit tests for optical liquid-glass resize light policy and HiDPI bespoke precision resize cursors.
/// </summary>
[TestClass]
public sealed class OpticalResizeAndCursorTests
{
    [TestMethod]
    public void OpticalPalette_LightAndDarkSurfaces_UseLuminousPearlescentRefractionNeverFlatBlack()
    {
        var lightMono = default(PanelColorFieldPolicy.ColorFieldPalette) with
        {
            IsLightSurface = true,
            AccentHighlight = Color.FromRgb(0x2B, 0x2D, 0x32),
            Orb1Core = Color.FromRgb(0xDC, 0xE2, 0xEA)
        };
        var lightPalette = OpticalResizeVisualPolicy.ResolvePalette(lightMono);

        Assert.IsTrue(lightPalette.IsLightSurface);
        Assert.IsTrue(RelativeLuma(lightPalette.FiligreePeak) >= 0.95,
            $"Light glass filigree peak must be pearlescent luminous white, got {lightPalette.FiligreePeak}.");
        Assert.IsTrue(RelativeLuma(lightPalette.SpotlightCore) >= 0.95,
            $"Light glass spotlight core must be luminous white, got {lightPalette.SpotlightCore}.");
        // Harmonized jewel accent on light surface must never collapse to black/muddy charcoal
        Assert.IsTrue(lightPalette.LuminousAccent.B >= 0x80 || RelativeLuma(lightPalette.LuminousAccent) >= 0.28,
            $"Light glass optical accent must remain translucent & luminous, got {lightPalette.LuminousAccent}.");

        var darkPalette = OpticalResizeVisualPolicy.ResolvePalette(
            PanelColorFieldPolicy.Resolve(null, Color.FromRgb(0x6D, 0x90, 0xF5), followArtwork: false));
        Assert.IsFalse(darkPalette.IsLightSurface);
        Assert.IsTrue(RelativeLuma(darkPalette.FiligreePeak) >= 0.95);
        Assert.IsTrue(RelativeLuma(darkPalette.SpotlightCore) >= 0.95);

        // forceDarkGlass overrides light field cleanly (used by SquareSleeve & MinimalLyricBar)
        var forcedDark = OpticalResizeVisualPolicy.ResolvePalette(lightMono, forceDarkGlass: true);
        Assert.IsFalse(forcedDark.IsLightSurface);

        // Warm dark espresso/bronze album must keep warm champagne-gold refraction — never inject cold blue!
        var warmEspresso = default(PanelColorFieldPolicy.ColorFieldPalette) with
        {
            IsLightSurface = false,
            AccentHighlight = Color.FromRgb(0x8C, 0x5E, 0x38),
            Orb1Core = Color.FromRgb(0x6B, 0x44, 0x23)
        };
        var warmPalette = OpticalResizeVisualPolicy.ResolvePalette(warmEspresso);
        Assert.IsTrue(warmPalette.LuminousAccent.R > warmPalette.LuminousAccent.B,
            $"Warm dark album optical accent must stay warm (R > B), got {warmPalette.LuminousAccent}.");
    }

    [TestMethod]
    public void TaperedFiligreeBrush_FadesToZeroAlphaAtBothTipsForAllEdges()
    {
        var edges = new[] { "Top", "Bottom", "Left", "Right", "TopLeft", "TopRight", "BottomLeft", "BottomRight" };
        var peak = Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF);
        var wing = Color.FromArgb(0xCC, 0x4F, 0x79, 0xE8);

        foreach (string edge in edges)
        {
            var brush = OpticalResizeVisualPolicy.CreateTaperedFiligreeBrush(edge, peak, wing);
            Assert.IsTrue(brush.IsFrozen, $"Tapered filigree brush for {edge} should be frozen for zero-overhead reuse.");
            Assert.AreEqual(5, brush.GradientStops.Count);
            Assert.AreEqual(0, brush.GradientStops[0].Color.A, $"{edge} leading tip must fade cleanly to alpha 0.");
            Assert.AreEqual(peak, brush.GradientStops[2].Color, $"{edge} midpoint must carry pearlescent peak.");
            Assert.AreEqual(0, brush.GradientStops[4].Color.A, $"{edge} trailing tip must fade cleanly to alpha 0.");
        }
    }

    [TestMethod]
    public void NormalizePointerToPerimeter_ProjectsAndClampsToActiveEdgeOrCorner()
    {
        var topMid = OpticalResizeVisualPolicy.NormalizePointerToPerimeter(new Point(318, 42), 636, 224, "Top");
        Assert.AreEqual(0.5, topMid.X, 1e-6);
        Assert.AreEqual(0.0, topMid.Y, 1e-6);

        var bottomFar = OpticalResizeVisualPolicy.NormalizePointerToPerimeter(new Point(999, -20), 636, 224, "Bottom");
        Assert.AreEqual(1.0, bottomFar.X, 1e-6);
        Assert.AreEqual(1.0, bottomFar.Y, 1e-6);

        var topRightCorner = OpticalResizeVisualPolicy.NormalizePointerToPerimeter(new Point(400, 120), 636, 224, "TopRight");
        Assert.IsTrue(topRightCorner.X >= 0.86, $"TopRight spotlight should anchor to top-right bevel, got X={topRightCorner.X}");
        Assert.IsTrue(topRightCorner.Y <= 0.18, $"TopRight spotlight should anchor to top-right bevel, got Y={topRightCorner.Y}");
    }

    [TestMethod]
    public void LuxuryResizeCursorFactory_ResolvesDpiPixelBucketsCleanly()
    {
        Assert.AreEqual(32, LuxuryResizeCursorFactory.ResolveCursorPixelSize(1.0));
        Assert.AreEqual(40, LuxuryResizeCursorFactory.ResolveCursorPixelSize(1.25));
        Assert.AreEqual(48, LuxuryResizeCursorFactory.ResolveCursorPixelSize(1.5));
        Assert.AreEqual(56, LuxuryResizeCursorFactory.ResolveCursorPixelSize(1.75));
        Assert.AreEqual(64, LuxuryResizeCursorFactory.ResolveCursorPixelSize(2.0));
        Assert.AreEqual(80, LuxuryResizeCursorFactory.ResolveCursorPixelSize(2.5));
        Assert.AreEqual(96, LuxuryResizeCursorFactory.ResolveCursorPixelSize(3.0));
        Assert.AreEqual(32, LuxuryResizeCursorFactory.ResolveCursorPixelSize(double.NaN));
        Assert.AreEqual(96, LuxuryResizeCursorFactory.ResolveCursorPixelSize(4.5));
    }

    [TestMethod]
    public void LuxuryResizeCursorFactory_CreatesAntiAliasedCachedCursorsAcrossAllDirectionsOnStaThread()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var kinds = new[]
                {
                    LuxuryResizeCursorKind.NorthSouth,
                    LuxuryResizeCursorKind.EastWest,
                    LuxuryResizeCursorKind.NorthWestSouthEast,
                    LuxuryResizeCursorKind.NorthEastSouthWest
                };

                foreach (var kind in kinds)
                {
                    // 200% DPI (64x64) straight-alpha BGRA buffer contains transparent background, pearlescent white halo, and obsidian core
                    byte[] pixels = LuxuryResizeCursorFactory.RenderCursorBgraPixels(kind, 64);
                    Assert.AreEqual(64 * 64 * 4, pixels.Length);

                    int opaqueWhiteHaloPixels = 0;
                    int obsidianCorePixels = 0;
                    int transparentPixels = 0;
                    for (int i = 0; i < pixels.Length; i += 4)
                    {
                        byte b = pixels[i], g = pixels[i + 1], r = pixels[i + 2], a = pixels[i + 3];
                        if (a == 0)
                        {
                            transparentPixels++;
                            continue;
                        }

                        if (a >= 200 && r >= 230 && g >= 230 && b >= 230)
                            opaqueWhiteHaloPixels++;
                        else if (a >= 200 && r <= 40 && g <= 45 && b <= 60)
                            obsidianCorePixels++;
                    }

                    Assert.IsTrue(transparentPixels > 2500, $"{kind} cursor should keep clean transparent margins.");
                    Assert.IsTrue(opaqueWhiteHaloPixels >= 60, $"{kind} cursor must have a crisp pearlescent halo ({opaqueWhiteHaloPixels} px).");
                    Assert.IsTrue(obsidianCorePixels >= 40, $"{kind} cursor must have a crisp obsidian core ({obsidianCorePixels} px).");

                    // Native cursor handle creation & static cache identity
                    Cursor first = LuxuryResizeCursorFactory.GetCursor(kind, 2.0);
                    Cursor second = LuxuryResizeCursorFactory.GetCursor(kind, 2.0);
                    Assert.IsNotNull(first);
                    Assert.AreSame(first, second, $"{kind} cursor should be cached by (kind, DPI bucket).");
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
            throw new AssertFailedException($"STA cursor verification failed: {failure}", failure);
    }

    [TestMethod]
    public void OpticalResizeHotPath_RepeatedCursorAndSpotlightUpdates_ProduceZeroGdiOrUserHandleGrowth()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var kinds = new[]
                {
                    LuxuryResizeCursorKind.NorthSouth,
                    LuxuryResizeCursorKind.EastWest,
                    LuxuryResizeCursorKind.NorthWestSouthEast,
                    LuxuryResizeCursorKind.NorthEastSouthWest
                };

                // Warm the cursor cache across common DPI scales
                foreach (var kind in kinds)
                {
                    _ = LuxuryResizeCursorFactory.GetCursor(kind, 1.0);
                    _ = LuxuryResizeCursorFactory.GetCursor(kind, 1.5);
                    _ = LuxuryResizeCursorFactory.GetCursor(kind, 2.0);
                }

                var palette = OpticalResizeVisualPolicy.ResolvePalette(
                    PanelColorFieldPolicy.Resolve(null, Color.FromRgb(0x6D, 0x90, 0xF5), followArtwork: false));
                var outer = OpticalResizeVisualPolicy.CreateMutableSpotlightBrush(
                    palette.OuterHaloCore, palette.SpotlightEdge, palette.OuterHaloEdge, 0.28, 0.42);
                var inner = OpticalResizeVisualPolicy.CreateMutableSpotlightBrush(
                    palette.SpotlightCore, palette.SpotlightMid, palette.SpotlightEdge, 0.22, 0.34);

                IntPtr procHandle = Process.GetCurrentProcess().Handle;
                uint gdiBefore = GetGuiResources(procHandle, 0);
                uint userBefore = GetGuiResources(procHandle, 1);

                for (int i = 0; i < 1000; i++)
                {
                    var kind = kinds[i & 3];
                    _ = LuxuryResizeCursorFactory.GetCursor(kind, (i % 3) switch { 0 => 1.0, 1 => 1.5, _ => 2.0 });
                    var uv = OpticalResizeVisualPolicy.NormalizePointerToPerimeter(new Point(i % 636, i % 224), 636, 224, "TopRight");
                    outer.Center = uv;
                    outer.GradientOrigin = uv;
                    inner.Center = uv;
                    inner.GradientOrigin = uv;
                }

                uint gdiAfter = GetGuiResources(procHandle, 0);
                uint userAfter = GetGuiResources(procHandle, 1);

                Assert.AreEqual(gdiBefore, gdiAfter, $"GDI handles leaked during 1000 resize hot-path iterations ({gdiBefore} -> {gdiAfter}).");
                Assert.AreEqual(userBefore, userAfter, $"USER handles leaked during 1000 resize hot-path iterations ({userBefore} -> {userAfter}).");
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
            throw new AssertFailedException($"STA handle leak stress test failed: {failure}", failure);
    }

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(IntPtr hProcess, uint uiFlags);

    private static double RelativeLuma(Color c) =>
        (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
}
