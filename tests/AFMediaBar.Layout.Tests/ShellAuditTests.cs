using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Layout;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static AFMediaBar.Classes.Interop.NativeMethods;

namespace AFMediaBar.Layout.Tests;

/// <summary>离屏复核任务栏、歌词和多屏窗口行为。 / Offscreen shell, lyric and multiple-display regression tests.</summary>
[TestClass, DoNotParallelize]
public sealed class ShellAuditTests
{
    [STATestMethod]
    public void Bug837_RightAlignedShrinkThenGrowRepairsMixedDpiHostAndNativeClipAtSettle()
    {
        using var child = new HwndSource(new HwndSourceParameters("Resize", 1920, 96) { WindowStyle = WS_POPUP });
        var dock = new TaskbarDockService(new DisplayMonitorService());
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings { WindowMode = WindowMode.Taskbar });
            foreach (var (position, padding) in new[] { (TaskbarBarPosition.End, -8), (TaskbarBarPosition.Start, 1100) })
            foreach (var (monitor, dpi) in new[] { (1.5, 2d), (2d, 1.5), (1d, 1.5), (1d, 1d) })
            {
                var control = new TaskBarMediaControl();
                control.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
                control.UpdateSongInfo(MediaSnapshot.Disconnected with { IsConnected = true, Title = "Sunrise", Artist = "Test" });
                var canvas = new Canvas { ClipToBounds = true, Width = 320, Height = 40 };
                canvas.Children.Add(control);
                int Left(int size) => TaskbarBarPlacementCalculator.Calculate(
                    1920, size, 96, 40, new TaskbarPrimaryRange(40, 1880), position, padding, 0, monitor, 2).Primary;
                var motion = new CapsuleResizeCoordinator();
                motion.Reset(380);
                (nint, bool, int, int, int, int)? cached = null;
                foreach (int target in new[] { 190, 380 })
                {
                    motion.Request(target, 0);
                    motion.CommitPending(181);
                    int frames = 0;
                    while (motion.IsAnimating && frames++ < 120)
                    {
                        motion.Advance(16);
                        int width = (int)Math.Round(motion.Value * monitor);
                        int extent = (int)Math.Round(motion.PaintLength * monitor);
                        control.ApplyPrimaryLength(motion.Value);
                        TaskbarWindow.ReconcileCanvasHostSize(canvas, 1920, 96, dpi, dpi);
                        TaskbarWindow.ApplyCapsuleDpi(control, width, (int)(40 * monitor), monitor, dpi, dpi);
                        Canvas.SetLeft(control, Left(width) / dpi);
                        canvas.Measure(new Size(canvas.Width, canvas.Height));
                        canvas.Arrange(new Rect(0, 0, canvas.Width, canvas.Height));
                        var body = control.TransformToAncestor(canvas).TransformBounds(new Rect(control.RenderSize));
                        var rect = new RECT { Left = Left(extent), Right = Left(extent) + extent, Bottom = 96 };
                        var key = (child.Handle, true, rect.Left, 0, rect.Right, 96);
                        Assert.IsTrue(body.Right <= canvas.RenderSize.Width);
                        if (VisualTreeHelper.GetClip(control) is { } clip)
                            Assert.IsTrue(clip.Bounds.Right >= control.RenderSize.Width - .51,
                                $"clip={clip.Bounds} render={control.RenderSize} frame={frames}");
                        Assert.AreEqual((double)Left(width) + width, body.Right * dpi, .51,
                            $"monitor={monitor} dpi={dpi} frame={frames} width={control.Width} body={body}");
                        Assert.IsTrue(body.Left * dpi >= rect.Left - .51 && body.Right * dpi <= rect.Right + .51);
                        if (target == 380 && !motion.IsAnimating)
                        {
                            Assert.IsTrue(cached == key);
                            Assert.IsFalse(TaskbarWindow.MatchesNativePaintRegion(key));
                        }
                        if (!TaskbarWindow.CanReuseCapsuleRegion(cached, key, !motion.IsAnimating))
                        {
                            Assert.IsTrue(dock.ApplyInputRegion(child.Handle, [rect]));
                            cached = key;
                        }
                        if (target == 380 && frames == 2)
                        {
                            rect.Right -= 90;
                            Assert.IsTrue(dock.ApplyInputRegion(child.Handle, [rect]));
                            canvas.Width = 320;
                        }
                    }
                    Assert.IsTrue(frames > 2 && !motion.IsAnimating);
                    Assert.AreEqual((double)target, motion.Value);
                    Assert.IsTrue(TaskbarWindow.MatchesNativePaintRegion(cached!.Value));
                }
            }
        }
        finally { SettingsManager.Replace(saved); }
    }

    private delegate int MapRect(nint from, nint to, ref RECT area, uint count);

    [TestMethod]
    public void ZeroOffsetNativeMappingDoesNotReusePreviousLastError()
    {
        var map = typeof(TaskbarWindow).GetMethod("MapDockedTaskbarClientRect",
            BindingFlags.NonPublic | BindingFlags.Static)!.CreateDelegate<MapRect>();
        var area = new RECT { Left = -1600, Top = -400, Right = 0, Bottom = 2160 };
        Marshal.SetLastSystemError(5);
        int delta = map(0, 0, ref area, 2);
        int error = Marshal.GetLastPInvokeError();
        Assert.AreEqual(0, delta);
        Assert.AreEqual(0, error);
        Assert.AreEqual(-1600, area.Left);
    }

    [TestMethod]
    public void ShadowOverhangKeepsTheSystemCoordinateOnPortraitMonitor()
    {
        DesktopCardWorkArea[] work = [new(new(-1600, -400, 1600, 2560), 144, 144), new(new(0, 0, 1920, 1040))];
        Assert.AreEqual(new System.Drawing.Point(-850, -420), DesktopCardPlacementPolicy.Restore(-850, -420, 96, work));
        Assert.AreEqual(new System.Drawing.Point(-1620, 0), DesktopCardPlacementPolicy.Restore(-1620, 0, 96, work));
        Assert.IsNull(DesktopCardPlacementPolicy.Restore(double.NaN, 0, 96, work));
    }

    [STATestMethod]
    public void BothStripsContributeHeightOnlyWhenVisible()
    {
        var strip = new Border { Height = 30, Margin = new Thickness(2, 5, 1, 3) };
        strip.Measure(new Size(300, 40));
        Assert.AreEqual(38d, TaskbarFullPanelWindow.StripHeight(strip));
        strip.Arrange(new Rect(0, 0, 300, 40));
        Assert.AreEqual(38d, TaskbarFullPanelWindow.StripHeight(strip));
        strip.Visibility = Visibility.Collapsed;
        Assert.AreEqual(0d, TaskbarFullPanelWindow.StripHeight(strip));
    }

    [TestMethod]
    public void DuplicateAndBlankCuesDoNotTrapReverseTurntableSelection()
    {
        LyricLine[] lines = [new(0, 3, "A"), new(3, 4, " "), new(4, 8, "B"), new(4, 8, "C"), new(8, 10, "D")];
        Assert.AreEqual(0d, SleeveCue.SelectLine(lines, 5, -Math.PI / 3, 10));
        Assert.AreEqual(8d, SleeveCue.SelectLine(lines, 5, Math.PI / 3, 10));
        Assert.IsTrue(KineticLyricPresenter.UseRtlShaping("سلام"));
        Assert.IsFalse(KineticLyricPresenter.UseRtlShaping("早安"));
    }

    [STATestMethod]
    public void CapsuleKeepsAllForegroundPixelsAcrossHorizontalOffsetsAt192Dpi()
    {
        var saved = SettingsManager.Current;
        try
        {
            SettingsManager.Replace(new AppSettings { WindowMode = WindowMode.Taskbar, LyricsEnabled = true, TwoLineLyricsEnabled = true });
            SettingsManager.SetCapsuleNextLinePreviewEnabled(true);
            var song = MediaSnapshot.Disconnected with
            {
                IsConnected = true, SourceId = "Test", Title = "朝阳 Sunrise", Artist = "Test", Position = 2, Duration = 25,
                Lyrics = new LyricsResult("Test", LyricsTextParser.Parse("[00:01]朝阳 Sunrise\n[00:05]晚霞 Sunset"))
            };
            var control = new TaskBarMediaControl();
            control.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, 100);
            control.ApplyPrimaryLength(380);
            control.UpdateSongInfo(song);
            control.ApplyTaskbarExperienceSettings();
            TaskbarWindow.ApplyCapsuleDpi(control, 380, 40, 1, 1, 1);
            var canvas = new Canvas();
            canvas.Children.Add(control);
            byte[]? baseline = null;
            foreach (var left in new[] { 0, 80, 240, 470, 580 })
            {
                Canvas.SetLeft(control, left);
                canvas.Measure(new Size(960, 40));
                canvas.Arrange(new Rect(0, 0, 960, 40));
                var bitmap = new RenderTargetBitmap(1920, 80, 192, 192, PixelFormats.Pbgra32);
                bitmap.Render(canvas);
                byte[] pixels = new byte[760 * 80 * 4];
                bitmap.CopyPixels(new Int32Rect(left * 2, 0, 760, 80), pixels, 760 * 4, 0);
                if (Environment.GetEnvironmentVariable("MELOS_SHELL_QA") is string directory && Directory.Exists(directory))
                {
                    using var file = File.Create(Path.Combine(directory, $"capsule-{left}-192.png"));
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    png.Save(file);
                }
                Assert.IsTrue(pixels.Count(value => value != 0) > 1000);
                baseline ??= pixels;
                Assert.IsTrue(pixels.AsSpan().SequenceEqual(baseline), $"x={left}");
            }
        }
        finally { SettingsManager.Replace(saved); }
    }

    [STATestMethod]
    public void DockedRootDoesNotRetainStartupWidthOnMixedDpiMonitors()
    {
        foreach (double scale in new[] { 1, 1.25, 1.5, 2 })
        {
            var frame = new Border { Width = 320, Height = 40 };
            TaskbarWindow.ReconcileCanvasHostSize(frame, 1920, 48, scale, scale);
            frame.Measure(new Size(1920 / scale, 48 / scale));
            frame.Arrange(new Rect(0, 0, 1920 / scale, 48 / scale));
            Assert.AreEqual(1920, frame.ActualWidth * scale, .01);
            Assert.AreEqual(48, frame.ActualHeight * scale, .01);
            TaskbarWindow.ReconcileCanvasHostSize(frame, 72, 2560, scale, scale);
            Assert.AreEqual(72, frame.Width * scale, .01);
            Assert.AreEqual(2560, frame.Height * scale, .01);
        }
    }

    [TestMethod]
    public void CenteredTrayWithWidgetsAndOneFreeSpanKeepsLeftAnchor()
    {
        foreach (var dpi in new[] { 1, 1.25, 1.5, 2 })
        {
            int left = (int)Math.Round(168 * dpi);
            Assert.AreEqual(TaskbarBarPosition.Start, TaskbarAutoPositionPolicy.Resolve(
                TaskbarEdge.Bottom, true, [new(left, 1760)], 240, 1920, dpi));
            Assert.AreEqual(TaskbarBarPosition.End, TaskbarAutoPositionPolicy.Resolve(
                TaskbarEdge.Bottom, false, [new(left, 1760)], 240, 1920, dpi));
        }
    }

    [TestMethod]
    public void NarrowSlotPreservesSingleRoundControl()
    {
        foreach (var component in new[] { TaskbarRestComponent.Favorite, TaskbarRestComponent.Volume,
            TaskbarRestComponent.MediaControls, TaskbarRestComponent.OutputDevice })
        {
            var layout = TaskbarRestLayoutPolicy.ArrangeIcons([component], _ => 30, 34, 6);
            Assert.AreEqual(2d, layout.Find(component)?.Left);
        }
    }

    [TestMethod]
    public void InvalidOrLargeCoordinatesDoNotWrapIntoFreeSpace()
    {
        Assert.AreEqual(0, TaskbarFreeRangeCalculator.Calculate(-1, [], 0, 0).Count);
        Assert.AreEqual(0, TaskbarFreeRangeCalculator.Calculate(1920, [new(int.MinValue, int.MaxValue)], 0, 5).Count);
        var drag = TaskbarBarPlacementCalculator.ResolveDragPlacement(int.MinValue, [new(0, 300), new(500, 800)], 120, 800, 0);
        Assert.AreEqual(0, drag.SelectedRange.Start);
        Assert.AreEqual(100d, TaskbarVerticalLayout.ResolveThicknessScalePercent(double.NaN, double.NaN));
    }

    [TestMethod]
    public void SquareAnchorUsesNearestTaskbarEdgeAndClampsOversizedMargins()
    {
        var desktop = new Rect(-1600, -400, 1600, 2560);
        var left = new Rect(-1660, 600, 60, 60);
        var popup = NotificationPlacementCalculator.Calculate(desktop, new Size(380, 100),
            TrackChangeNotificationPosition.Capsule, 16, left);
        Assert.AreEqual(new Point(-1584, 580), popup);
        var small = new Rect(0, 0, 420, 110);
        var safe = NotificationPlacementCalculator.Calculate(small, new Size(380, 100),
            TrackChangeNotificationPosition.Capsule, 180, new Rect(double.NaN, 0, 40, 40));
        Assert.IsTrue(small.Contains(new Rect(safe, new Size(380, 100))));
    }

    [TestMethod]
    public void DisplayModesRestoreAlsoCopiesIslandPositionAndAppearance()
    {
        var source = new AppSettings { DynamicIslandLeft = -950, DynamicIslandTop = 412,
            DynamicIslandEdge = DynamicIslandEdge.Left, DynamicIslandEdgeDocked = true,
            DynamicIslandBackgroundMode = DynamicIslandBackgroundMode.Transparent };
        var defaults = new AppSettings();
        Assert.IsTrue(SettingsResetPolicy.CanRestoreSurface(SettingsResetScope.DisplayModes, defaults, source));
        var restored = SettingsResetPolicy.RestoreSurface(SettingsResetScope.DisplayModes, defaults, source);
        Assert.AreEqual(-950d, restored.DynamicIslandLeft);
        Assert.AreEqual(412d, restored.DynamicIslandTop);
        Assert.AreEqual(DynamicIslandEdge.Left, restored.DynamicIslandEdge);
        Assert.IsTrue(restored.DynamicIslandEdgeDocked);
        Assert.AreEqual(DynamicIslandBackgroundMode.Transparent, restored.DynamicIslandBackgroundMode);
    }

    [STATestMethod]
    public void TransparentIndexedAndHighDepthPixelsCannotSupplyAnAccent()
    {
        var palette = new BitmapPalette([Color.FromArgb(0, 220, 36, 48), Colors.Blue]);
        var indexed = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Indexed8, palette, new byte[1024], 32);
        Assert.IsNull(ArtworkColorExtractor.ExtractAccentColor(indexed));
        var rgba = Enumerable.Range(0, 32 * 32).SelectMany(_ => new ushort[] { 60000, 3000, 6000, 0 }).ToArray();
        Assert.IsNull(ArtworkColorExtractor.ExtractAccentColor(BitmapSource.Create(32, 32, 96, 96,
            PixelFormats.Rgba64, null, rgba, 32 * 8)));
    }

    [STATestMethod]
    public void VerticalFlowClipUsesTheShortSideForBothRadii()
    {
        var flow = new GradFlowSurface();
        flow.Configure(PlayerVisualTheme.Caustics, null, true);
        flow.Measure(new Size(44, 160));
        flow.Arrange(new Rect(0, 0, 44, 160));
        flow.UpdateLayout();
        var clip = (RectangleGeometry)flow.Clip;
        Assert.AreEqual(22d, clip.RadiusX);
        Assert.AreEqual(22d, clip.RadiusY);
        flow.ReleaseResources();
    }

    [STATestMethod]
    public void NoiseTileMatchesPhysicalPixelsAtFractionalScales()
    {
        foreach (var scale in new[] { 1.0, 1.25, 1.5, 1.75, 2.0, 2.25 })
        {
            var brush = BlueNoiseDitherBrush.ForDpi(false, new DpiScale(scale, scale));
            Assert.IsTrue(brush.IsFrozen);
            Assert.AreEqual(BlueNoiseDitherBrush.TileSize, brush.Viewport.Width * scale, .01);
            Assert.AreEqual(BlueNoiseDitherBrush.TileSize, brush.Viewport.Height * scale, .01);
        }
    }

    [TestMethod]
    public void AlbumLyricInkIsCheckedAfterTintAndAlphaComposition()
    {
        foreach (var accent in new[] { Colors.White, Colors.Black, Colors.LightBlue, Colors.MidnightBlue, Colors.OrangeRed })
        foreach (bool lightSource in new[] { false, true })
        foreach (bool focus in new[] { false, true })
        foreach (bool dark in new[] { false, true })
        {
            var source = PanelColorFieldPolicy.BuildFromColor(accent, Colors.DarkOrange, lightSource, isChromatic: true);
            var field = CapsulePalette.Resolve(source, accent, Colors.DarkOrange, focus, dark,
                PlayerForegroundMode.Automatic, album: true, 88);
            var opacity = CapsulePalette.AlbumOpacity(field.IsLightSurface, dark, 88, false, false);
            foreach (var stop in new[] { field.FieldStart, field.FieldMid, field.FieldEnd })
            foreach (var ink in new[] { field.LyricSung, field.LyricPeak, field.LyricUnsung })
                Assert.IsTrue(CapsuleContrastPolicy.Legible(ink, stop, CapsuleContrastPolicy.ReferenceTaskbar(dark), opacity));
        }
    }

    [TestMethod]
    public void SolidSurfaceKeepsCustomizedBackgroundAndProtectsTextContrast()
    {
        foreach (var color in Enumerable.Range(0, 256).Select(i => Color.FromRgb((byte)i, (byte)i, (byte)i))
            .Append(Color.FromRgb(187, 74, 161)).Append(Color.FromRgb(53, 139, 102)))
        {
            var field = SolidCardThemePalette.BuildColorFieldPalette(color);
            Assert.AreEqual(color, field.FieldMid);
            foreach (var ink in new[] { field.LyricSung, field.DockInkStrong, field.DockInk, field.LyricContext })
                Assert.IsTrue(CapsuleContrastPolicy.Legible(ink, color, color, 1), $"{color} {ink}");
            Assert.IsTrue(PanelArtworkPalettePolicy.ContrastRatio(
                CapsuleContrastPolicy.Composite(field.LyricUnsung, color), color) >= 3);
        }
    }
}
