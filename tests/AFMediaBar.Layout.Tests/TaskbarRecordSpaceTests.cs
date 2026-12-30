using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Models.Layout;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Part = AFMediaBar.Classes.Settings.TaskbarRestComponent;
using Slot = AFMediaBar.Classes.Models.Layout.TaskbarPrimaryRange;
using Gap = AFMediaBar.Classes.Services.TaskbarFreeRangeCalculator;
using Probe = AFMediaBar.Classes.Services.TaskbarOccupiedAreaProbe;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class TaskbarRecordSpaceTests
{
    [TestMethod]
    [DataRow(1.0)]
    [DataRow(1.25)]
    [DataRow(1.5)]
    [DataRow(1.75)]
    [DataRow(2.0)]
    public void Bug1407_NewAppShrinksImmediatelyAndTwoRealReadsRestoreTheOriginalGap(double dpi)
    {
        // Classic Win10 with Search, running applications, weather and the tray.
        int Px(int dip) => (int)Math.Round(dip * dpi);
        int edge = TaskbarWindow.ResolveEdgePaddingPixels(dpi), length = Px(1024);
        int weather = Px(757), diameter = (int)Math.Ceiling(18 * dpi);
        var margins = new Gap.DockMargins(length, edge, dpi, default);
        IReadOnlyList<Slot> Read(int lastIcon)
        {
            Assert.IsTrue(Probe.TryCalculateSafeRanges(length, [new(Px(467), lastIcon)],
                [new(0, Px(48)), new(Px(48), Px(368)), new(Px(368), Px(464)),
                 new(weather, Px(835)), new(Px(835), length)], edge, Probe.ProbeGap(LayoutOrientation.Horizontal, dpi), out var areas));
            return areas;
        }

        IReadOnlyList<Slot>? pending = null;
        Slot? prior = null;
        Slot Apply(IReadOnlyList<Slot> sample)
        {
            prior = Gap.SelectStable(sample, TaskbarBarPosition.End, Px(285), prior, ref pending, margins: margins);
            return margins.Fit(prior.Value);
        }

        var before = Apply(Read(Px(689)));
        int pad = Probe.ResolveOccupiedGapPixels(dpi);
        Assert.AreEqual(new Slot(Px(689) + pad, weather - pad), before);
        Assert.AreEqual(before, Apply(Read(Px(689))), "Focusing an existing icon should not change geometry.");
        int tight = weather - diameter - 2;
        var record = new Slot(tight + 1, weather - 1);
        Assert.AreEqual(record, Apply(Read(tight)), "A decorative inset must not cause a one-frame gap.");
        var released = Read(Px(689));
        Assert.AreEqual(record, Apply(released));
        Assert.AreEqual(record, Apply(released), "Replaying a cached measurement must not grow the hit region.");
        Assert.AreEqual(before, Apply(Read(Px(689))));
        Assert.AreEqual(default(Slot), Apply(Read(tight + 1)));
        Assert.IsNull(pending);
        Assert.AreEqual(default(Slot), Apply(Read(tight)));
        Assert.AreEqual(record, Apply(Read(tight)));
        Assert.AreEqual(record, Apply(Read(Px(689))));
        Assert.AreEqual(record, Apply(Read(tight)), "A second app arrived while expanding.");
        Assert.AreEqual(record, Apply(Read(Px(468))));
        Assert.AreEqual(Px(468) + pad, Apply(Read(Px(468))).Start);
    }

    [TestMethod]
    public void Bug1407_LiveStartSearchAndScreenEdgesRemainHardLimits()
    {
        var buttons = new Gap.LiveButtons(new(300, 360), new(360, 630));
        var margins = new Gap.DockMargins(1380, 6, 1, buttons);
        Assert.AreEqual(new Slot(6, 300), margins.Fit(buttons.Limit(new(6, 450))));
        Assert.AreEqual(new Slot(630, 648), margins.Fit(buttons.Limit(new(477, 648))));
        Assert.AreEqual(default(Slot), margins.Fit(buttons.Limit(new(477, 647))));
        Assert.AreEqual(new Slot(282, 300), margins.Fit(buttons.Limit(new(282, 515))));
        Assert.AreEqual(new Slot(1295, 1374), margins.Fit(new(1290, 1374)));
        Assert.AreEqual(default(Slot), margins.Fit(default));
        // Only the right gap can hold 120 px once the normal inset is applied.
        IReadOnlyList<Slot>? pending = null;
        var pick = Gap.SelectStable([new(6, 129), new(900, 1300)], TaskbarBarPosition.Start, 120,
            null, ref pending, margins: margins);
        Assert.AreEqual(new Slot(905, 1295), margins.Fit(pick));
    }

    [TestMethod]
    [DataRow(1.0)]
    [DataRow(1.25)]
    [DataRow(1.5)]
    [DataRow(1.75)]
    [DataRow(2.0)]
    public void Bug1407_PixelSweepNeverStealsIconsOrOscillatesAtTheCutoff(double dpi)
    {
        int gap = Probe.ProbeGap(LayoutOrientation.Horizontal, dpi);
        int normal = Probe.ResolveOccupiedGapPixels(dpi);
        Assert.AreEqual(normal, Probe.ProbeGap(LayoutOrientation.Vertical, dpi));
        int edge = TaskbarWindow.ResolveEdgePaddingPixels(dpi);
        var margins = new Gap.DockMargins(1600, edge, dpi, default);
        int minimum = (int)Math.Ceiling(18 * dpi);
        foreach (bool appOnLeft in new[] { false, true })
        {
            Slot? saved = null;
            IReadOnlyList<Slot>? pending = null;
            for (int step = -620; step <= 620; step++)
            {
                int width = Math.Abs(step);
                int left = appOnLeft ? 1000 - width : 360;
                int right = left + width;
                Slot Sample()
                {
                    var raw = Gap.Calculate(1600, [new(0, left), new(right, 1600)], edge, gap);
                    saved = Gap.SelectStable(raw, TaskbarBarPosition.End, 320, saved, ref pending, margins: margins);
                    return margins.Fit(saved.Value);
                }
                var first = Sample();
                var confirmed = Sample();
                if (width < minimum + 2)
                {
                    Assert.AreEqual(default(Slot), first);
                    Assert.AreEqual(default(Slot), confirmed);
                    continue;
                }
                if (step != minimum + 2)
                    Assert.IsTrue(first.Length >= minimum && first.Start > left && first.End < right);
                Assert.AreEqual(Math.Max(minimum, width - 2 * normal), confirmed.Length);
                Assert.IsTrue(confirmed.Start > left && confirmed.End < right);
                Assert.IsNull(pending);
            }
        }
    }

    [STATestMethod]
    [DataRow(70, TaskbarLengthMode.FollowContent)]
    [DataRow(100, TaskbarLengthMode.Fixed)]
    [DataRow(125, TaskbarLengthMode.FollowContent)]
    public void Bug1407_CompactRecordRetainsTheFullRequestAndRestoresThroughTheSameControl(int thickness, TaskbarLengthMode mode)
    {
        var original = SettingsManager.Current;
        try
        {
            var app = new AppSettings { LayoutThicknessScalePercent = thickness };
            app.TaskbarExperience = app.TaskbarExperience with
            {
                LengthMode = mode, FixedLengthDip = 320,
                RestComponentOrder = [Part.MediaControls, Part.Artwork, Part.MediaText],
                IdleComponents = [Part.Artwork]
            };
            SettingsManager.Current = app;
            app = SettingsManager.Current;
            var saved = app.TaskbarExperience;
            var bar = new TaskBarMediaControl();
            bar.ApplyLayout(WindowMode.Taskbar, LayoutOrientation.Horizontal, 100, thickness);
            var track = MediaSnapshot.Disconnected with { IsConnected = true, IsPlaying = true,
                Title = "Luna", Artist = "Sol", SourceId = "test.player", Duration = 182, CanPlayPause = true };
            bar.UpdateSongInfo(track);
            bar.ApplyAppearanceSettings();
            var shell = (Border)bar.FindName("MainBorder");
            var cover = (Border)bar.FindName("SongImageBorder");
            var text = (FrameworkElement)bar.FindName("SongInfoStackPanel");
            var normal = bar.CurrentLayout!.Canvas.Height;
            void Layout(double width)
            {
                bar.ApplyPrimaryLength(width);
                int height = (int)Math.Ceiling(GapHeight(width) * 2);
                TaskbarWindow.ApplyCapsuleDpi(bar, (int)(width * 2), height, 2, 2, 2);
                bar.Measure(new Size(width, height / 2d));
                bar.Arrange(new Rect(0, 0, width, height / 2d));
                bar.UpdateLayout();
            }
            double GapHeight(double width) => TaskbarRestMetrics.FittedHeight(width, normal);
            double requested = 0;
            bar.DesiredSizeChanged += (_, e) => requested = e.Request.Width;
            Layout(320);
            bar.RefreshDesiredSize();
            var initial = requested;
            var fullCover = cover.Width;
            var minimum = bar.MinimumPrimaryLength;
            Assert.IsTrue(initial > normal);
            foreach (var width in new[] { Math.Ceiling(normal), 24, 18 })
            {
                Layout(width);
                Assert.IsFalse(bar.ShouldHideTaskbarWindow);
                Assert.AreEqual(Visibility.Visible, cover.Visibility);
                Assert.AreEqual(Visibility.Collapsed, text.Visibility);
                Assert.AreEqual(GapHeight(width), shell.Height, .01);
                Assert.AreEqual(normal, bar.CurrentLayout.Canvas.Height);
                var center = new Point(cover.ActualWidth / 2, cover.ActualHeight / 2);
                var onBar = cover.TranslatePoint(center, bar);
                Assert.AreEqual(width / 2, onBar.X, .51);
                Assert.AreEqual(GapHeight(width) / 2, onBar.Y, .51);
                Assert.IsTrue(cover.ActualWidth >= 16 && cover.ActualWidth <= width);
                DependencyObject? hit = null;
                VisualTreeHelper.HitTest(bar,
                    item => item is UIElement { IsHitTestVisible: false }
                        ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
                    result => { hit = result.VisualHit; return HitTestResultBehavior.Stop; },
                    new PointHitTestParameters(onBar));
                while (hit != null && hit != cover) hit = VisualTreeHelper.GetParent(hit);
                Assert.AreSame(cover, hit, "The center must reach the artwork action, not a clipped hover layer.");
                Assert.AreEqual(Part.Artwork, CapsulePreviewLayout.Create(app, false, 320, width).Parts.Single());
            }
            bar.RefreshDesiredSize();
            Assert.AreEqual(initial, requested, .01);
            Assert.AreEqual(minimum, bar.MinimumPrimaryLength, .01);
            bar.UpdateSongInfo(track with { Title = "Sea", IsPlaying = false });
            Layout(18);
            Assert.IsFalse(bar.ShouldHideTaskbarWindow);
            Layout(17);
            Assert.IsTrue(bar.ShouldHideTaskbarWindow);
            Layout(320);
            Assert.AreEqual(fullCover, cover.Width, .01);
            Assert.AreEqual(Visibility.Visible, text.Visibility);
            Assert.AreEqual(normal, shell.Height, .01);
            Assert.AreEqual(saved, app.TaskbarExperience);
            bar.UpdateSongInfo(MediaSnapshot.Disconnected);
            Layout(18);
            Assert.IsFalse(bar.ShouldHideTaskbarWindow);
            app.TaskbarExperience = saved with { IdleComponents = [], HideCapsuleArtwork = true };
            bar.ApplyTaskbarExperienceSettings();
            Layout(18);
            Assert.IsTrue(bar.ShouldHideTaskbarWindow);
            bar.UpdateSongInfo(track);
            Layout(18);
            Assert.IsTrue(bar.ShouldHideTaskbarWindow);
        }
        finally
        {
            SettingsManager.Current = original;
        }
    }
}
