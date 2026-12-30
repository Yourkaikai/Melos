using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ToggleSwitch = Wpf.Ui.Controls.ToggleSwitch;

namespace AFMediaBar.Layout.Tests;

[TestClass]
public sealed class SettingsPressMotionTests
{
    private static ResourceDictionary Styles() => new()
    {
        Source = new Uri("/AFMediaBar;component/Resources/SettingsComponentResources.xaml", UriKind.Relative)
    };

    [STATestMethod]
    public void SwitchKeepsNativeEndpointsWithoutStartingAnEntranceOrFallbackAnimation()
    {
        var toggle = new ToggleSwitch { Style = (Style)Styles()["AfSettingsToggleStyle"] };
        foreach (bool state in new[] { true, false, true })
        {
            toggle.IsChecked = state;
            toggle.Measure(new Size(100, 40));
            toggle.Arrange(new Rect(toggle.DesiredSize));
            var knob = (Border)toggle.Template.FindName("Knob", toggle);
            Assert.AreEqual(state, SettingsPressMotion.GetChecked(knob));
            Assert.AreEqual(state ? HorizontalAlignment.Right : HorizontalAlignment.Left, knob.HorizontalAlignment);
            Assert.IsTrue(knob.RenderTransform.Value.IsIdentity);
            Assert.IsFalse(knob.RenderTransform.HasAnimatedProperties);
        }
    }

    [STATestMethod]
    public void QuickThemeRowOwnsTheLabelAndKeepsThePillInsideBothTrackEnds()
    {
        var row = new ToggleSwitch { Style = (Style)Styles()["AfSettingsSheetSwitchStyle"], Content = "Follow system" };
        foreach (var state in new[] { false, true, false })
        {
            row.IsChecked = state;
            row.Measure(new Size(226, 48));
            row.Arrange(new Rect(0, 0, 226, 48));
            row.UpdateLayout();
            var track = (Border)row.Template.FindName("Switch", row);
            var thumb = (Border)row.Template.FindName("Knob", row);
            var label = (ContentPresenter)row.Template.FindName("ContentLabel", row);
            Assert.AreEqual(new Size(64, 28), track.RenderSize);
            Assert.AreEqual(new Size(37, 24), thumb.RenderSize);
            Assert.AreEqual(162, track.TranslatePoint(default, row).X, 0.01);
            Assert.AreEqual(state ? 25 : 2, thumb.TranslatePoint(default, track).X, 0.01);
            Assert.AreEqual("Follow system", label.Content);
            Assert.IsTrue(label.ActualWidth >= label.DesiredSize.Width - label.Margin.Right);
            var body = (DockPanel)VisualTreeHelper.GetParent(track);
            Assert.AreEqual(row.RenderSize, body.RenderSize);
            Assert.AreSame(Brushes.Transparent, body.Background);
            Assert.AreSame(body, VisualTreeHelper.GetParent(label));
            Assert.IsFalse(thumb.RenderTransform.HasAnimatedProperties);
        }
    }

    [STATestMethod]
    public void OnePieceSwitchPreservesTravelAndRestoresTheSystemOutline()
    {
        var styles = Styles();
        foreach (var sheet in new[] { false, true })
        {
            var toggle = new ToggleSwitch
            {
                Style = (Style)styles[sheet ? "AfSettingsSheetSwitchStyle" : "AfSettingsToggleStyle"],
            };
            toggle.Resources["AfSettingsSwitchThumbWidth"] = 23d;
            var layers = toggle.Resources.MergedDictionaries;
            var fallback = new ResourceDictionary();
            SettingsGlassPalette.ApplyWorkspace(fallback, Colors.Black, Colors.White, dark: true, highContrast: true);
            layers.Add(fallback);
            layers.Add(SettingsGlassPalette.CreateWindowGlass(dark: true, solidFallback: false));
            foreach (var plain in new[] { false, true, false })
            {
                layers[1] = SettingsGlassPalette.CreateWindowGlass(dark: true, solidFallback: plain);
                foreach (var on in new[] { true, false, true })
                {
                    toggle.IsChecked = on;
                    toggle.Measure(new Size(226, 48));
                    toggle.Arrange(new Rect(0, 0, 226, 48));
                    toggle.UpdateLayout();
                    var track = (Border)toggle.Template.FindName("Switch", toggle);
                    var knob = (Border)toggle.Template.FindName("Knob", toggle);
                    Assert.AreSame(track, VisualTreeHelper.GetParent(knob));
                    Assert.AreEqual(new Thickness(on && !plain ? 0 : 1), track.BorderThickness);
                    Assert.AreEqual(sheet ? new Size(37, 24) : new Size(23, 18), knob.RenderSize);
                    var x = knob.TranslatePoint(default, track).X;
                    Assert.AreEqual(sheet ? 2d : 3d, on ? track.ActualWidth - x - knob.ActualWidth : x, 0.01);
                    if (on)
                        Assert.AreSame(toggle.FindResource("AfSettingsSwitchFillBrush"), track.Background);
                }
            }
        }
    }

    [STATestMethod]
    public void VisualOptionsRetainTheirCheckAndPreviewPositionWhenDisabledOrRethemed()
    {
        var option = new RadioButton { Style = (Style)Styles()["AfSettingsVisualOptionStyle"], Content = "Light" };
        var layers = option.Resources.MergedDictionaries;
        var bounds = new Rect(0, 0, 132, 86);
        Point? origin = null;
        foreach (var dark in new[] { true, false })
        {
            layers.Clear();
            layers.Add(SettingsGlassPalette.CreateWindowGlass(dark, false));
            foreach (bool enabled in new[] { true, false })
            foreach (bool check in new[] { true, false })
            {
                option.IsEnabled = enabled;
                option.IsChecked = check;
                option.Measure(bounds.Size);
                option.Arrange(bounds);
                option.UpdateLayout();
                var mark = (Border)option.Template.FindName("Mark", option);
                var tile = (Border)option.Template.FindName("OptionTile", option);
                var preview = (ContentPresenter)option.Template.FindName("OptionContent", option);
                origin ??= preview.TranslatePoint(default, option);
                Assert.AreEqual(origin.Value, preview.TranslatePoint(default, option));
                Assert.AreEqual(check ? Visibility.Visible : Visibility.Collapsed, mark.Visibility);
                Assert.IsFalse(mark.IsHitTestVisible);
                Assert.AreSame(option.FindResource(check ? "AfSettingsSelectionBrush" : "AfSettingsWellBrush"), tile.Background);
                if (!enabled) Assert.AreSame(System.Windows.Input.Cursors.Arrow, option.Cursor);
            }
        }
    }

    [STATestMethod]
    public void InteractiveSliderGripStaysCenteredAndVanishesOnFallback()
    {
        var thumb = new Thumb { Style = (Style)Styles()["AfSettingsRowSliderThumbStyle"] };
        var field = (Brush)SettingsGlassPalette.CreateWindowGlass(dark: true, solidFallback: false)["AfSettingsSliderGripBrush"];
        foreach (var (background, enabled, visible) in new (Brush?, bool, bool)[]
        {
            (null, true, false), (field, true, true), (field, false, false),
            (Brushes.Transparent, true, false), (field, true, true), (null, true, false),
        })
        {
            thumb.Background = background;
            thumb.IsEnabled = enabled;
            thumb.Measure(new Size(160, 40));
            thumb.Arrange(new Rect(thumb.DesiredSize));
            thumb.UpdateLayout();
            var grip = (Border)thumb.Template.FindName("Grip", thumb);
            Assert.AreEqual(new Size(16, 24), thumb.RenderSize);
            Assert.AreEqual(visible ? Visibility.Visible : Visibility.Collapsed, grip.Visibility);
            Assert.IsFalse(grip.IsHitTestVisible);
            if (!visible) continue;
            foreach (double width in new[] { 0d, 12d, 14d, 0d })
            {
                SettingsPressMotion.SetGripSize(grip, width);
                thumb.UpdateLayout();
                var bounds = grip.TransformToAncestor(thumb).TransformBounds(new Rect(grip.RenderSize));
                Assert.AreEqual(width, bounds.Width, 0.01);
                Assert.AreEqual(8d, bounds.X + bounds.Width / 2, 0.01);
                Assert.AreEqual(12d, bounds.Y + bounds.Height / 2, 0.01);
                Assert.IsFalse(grip.RenderTransform.HasAnimatedProperties);
            }
        }
    }

    [STATestMethod]
    public void PageScrollThumbKeepsItsInputAreaAndContentWidthAtEveryStrength()
    {
        var body = new Border { Height = 960 };
        var viewer = new ScrollViewer { Style = (Style)Styles()["AfSettingsScrollStyle"], Content = body };
        viewer.Resources.MergedDictionaries.Add(SettingsGlassPalette.CreateWindowGlass(true, false));
        void Arrange()
        {
            viewer.Measure(new Size(420, 240));
            viewer.Arrange(new Rect(0, 0, 420, 240));
            viewer.UpdateLayout();
        }

        Arrange();
        var bar = (ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
        var track = (Track)bar.Template.FindName("PART_Track", bar);
        var thumb = track.Thumb;
        var face = (Grid)thumb.Template.FindName("Grip", thumb);
        var glow = (Border)thumb.Template.FindName("GripLight", thumb);
        Assert.AreEqual(Visibility.Visible, bar.Visibility);
        Assert.AreEqual(Orientation.Vertical, track.Orientation);
        Assert.IsTrue(track.IsDirectionReversed);
        Assert.AreEqual(ScrollBar.PageUpCommand, track.DecreaseRepeatButton.Command);
        Assert.AreEqual(ScrollBar.PageDownCommand, track.IncreaseRepeatButton.Command);
        Assert.AreEqual(396d, body.ActualWidth, 0.01);
        Assert.AreEqual(14d, thumb.ActualWidth, 0.01);
        Assert.IsTrue(bar.TranslatePoint(default, viewer).X >= body.ActualWidth + 10);
        Assert.AreEqual(viewer.ViewportHeight, track.ViewportSize, 0.01);
        Assert.AreEqual(viewer.ScrollableHeight, track.Maximum, 0.01);

        foreach (var value in new[] { 0d, 0.45, 0.75, 1, 0d })
        {
            SettingsPressMotion.SetScrollEmphasis(face, value);
            viewer.UpdateLayout();
            var box = face.TransformToAncestor(thumb).TransformBounds(new Rect(face.RenderSize));
            Assert.AreEqual(7, box.X + box.Width / 2, 0.01);
            Assert.AreEqual(3.6 + 2.4 * value, box.Width, 0.01);
            Assert.AreEqual(value, glow.Opacity, 0.01);
            Assert.AreEqual(14d, thumb.ActualWidth, 0.01);
            Assert.IsFalse(face.RenderTransform.HasAnimatedProperties);
        }

        body.Height = 60;
        Arrange();
        Assert.AreEqual(Visibility.Collapsed, bar.Visibility);
        Assert.AreEqual(396d, body.ActualWidth, 0.01);
    }

    [STATestMethod]
    public void ScrollThumbIsQuietOnSilkAndRestoresSystemInkInHighContrast()
    {
        foreach (bool dark in new[] { false, true })
        {
            var glass = SettingsGlassPalette.CreateWindowGlass(dark, false);
            var idle = (SolidColorBrush)glass["AfSettingsScrollThumbBrush"];
            var active = (SolidColorBrush)glass["AfSettingsScrollThumbHoverBrush"];
            Assert.IsTrue(idle.Color.A is >= 60 and <= 85);
            Assert.IsTrue(active.Color.A > idle.Color.A + 50);
            var fallback = new ResourceDictionary();
            SettingsGlassPalette.ApplyWorkspace(fallback, Colors.Black, Colors.White, dark, highContrast: true);
            Assert.AreSame(SystemColors.WindowTextBrush, fallback["AfSettingsScrollThumbBrush"]);
            Assert.AreSame(SystemColors.HighlightBrush, fallback["AfSettingsScrollThumbHoverBrush"]);
        }
    }

    [STATestMethod]
    public void SectionJumpOpensTheFoldoutAndKeepsItsSelectionWhenEverythingFits()
    {
        var style = (Style)Styles()["AfSettingsFoldoutStyle"];
        var panel = new StackPanel();
        var scroll = new ScrollViewer { Content = panel };
        var strip = new SettingsGroupStrip { Target = scroll };
        try
        {
            var first = new SettingsGroup { Style = style, Header = "First" };
            var second = new SettingsGroup { Style = style, Header = "Second", Content = new Border { Height = 40 } };
            panel.Children.Add(first);
            panel.Children.Add(second);
            scroll.Measure(new Size(400, 500));
            scroll.Arrange(new Rect(0, 0, 400, 500));
            scroll.UpdateLayout();
            strip.Rebuild();
            var expander = (Expander)second.Template.FindName("GroupExpander", second);
            Assert.IsFalse(expander.IsExpanded);
            strip.JumpCommand.Execute(strip.Groups[1]);
            Assert.IsTrue(expander.IsExpanded);
            Assert.AreEqual(0d, scroll.ScrollableHeight);
            Assert.IsTrue(strip.Groups[1].IsActive);
            Assert.IsFalse(strip.Groups[0].IsActive);
            strip.JumpToGroup(0);
            Assert.IsTrue(strip.Groups[0].IsActive);
            Assert.IsFalse(strip.Groups[1].IsActive);
            Assert.IsTrue(expander.IsExpanded);
        }
        finally
        {
            strip.Target = null;
        }
    }

    [STATestMethod]
    public void SliderRetainsAFullSizeHitTargetAndAnImmediateRailOutsideMainSettings()
    {
        var slider = new Slider { Style = (Style)Styles()["AfSettingsRowSliderStyle"], Value = 5 };
        slider.Measure(new Size(160, 40));
        slider.Arrange(new Rect(slider.DesiredSize));
        var rail = (Grid)slider.Template.FindName("ValueRail", slider);
        var thumb = (Thumb)slider.Template.FindName("SliderThumb", slider);
        var bounds = thumb.TransformToAncestor(slider).TransformBounds(new Rect(thumb.RenderSize));
        Assert.AreEqual(new Size(16, 24), bounds.Size);
        foreach (double height in new[] { 8d, 9d, 6d })
        {
            SettingsPressMotion.SetRailHeight(rail, height);
            var scale = (ScaleTransform)rail.RenderTransform;
            Assert.AreEqual(Math.Min(height, 8), rail.Height * scale.ScaleY, 0.001);
            Assert.IsFalse(scale.HasAnimatedProperties);
            Assert.AreEqual(bounds, thumb.TransformToAncestor(slider).TransformBounds(new Rect(thumb.RenderSize)));
            Assert.AreEqual(5d, slider.Value);
        }
    }
}
