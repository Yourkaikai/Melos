using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>检查胶囊示意与分段选项的高对比度反馈。 / Checks preview hover and keyboard focus contrast.</summary>
[TestClass]
public sealed class SettingsPreviewContrastTests
{
    private static XElement Style(string file, string key)
    {
        var xml = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "../../../../../src/AFMediaBar", file));
        return xml.Descendants().Single(e => e.Name.LocalName == "Style" &&
            e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == key));
    }

    [TestMethod]
    public void Bug293_PreviewHoverPreservesBothBackdropPolaritiesAndRestoresTheOrdinaryPalette()
    {
        var resources = new ResourceDictionary();
        foreach (bool dark in new[] { false, true })
        {
            SettingsGlassPalette.ApplyWorkspace(resources, Colors.SlateGray, Colors.Gold, dark, highContrast: true);
            Assert.AreSame(Brushes.Transparent, resources["AfSettingsPreviewHoverFillBrush"]);
            Assert.AreSame(SystemColors.WindowTextBrush, resources["AfSettingsPreviewHoverStrokeBrush"]);
            Assert.AreSame(SystemColors.WindowBrush, resources["AfSettingsPreviewHoverInsetBrush"]);

            SettingsGlassPalette.ApplyWorkspace(resources, Colors.SlateGray, Colors.Gold, dark, highContrast: false);
            Assert.AreSame(resources["AfSettingsHoverBrush"], resources["AfSettingsPreviewHoverFillBrush"]);
            Assert.AreSame(resources["AfSettingsAccentIndicatorBrush"], resources["AfSettingsPreviewHoverStrokeBrush"]);
            Assert.AreSame(Brushes.Transparent, resources["AfSettingsPreviewHoverInsetBrush"]);
        }
    }

    [TestMethod]
    public void Bug293_PreviewOutlinesDoNotMoveContentOrInterceptClicks()
    {
        var part = Style("Views/Pages/DisplayModesPage.xaml", "PreviewPart");
        var inset = part.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "HoverInset"));
        Assert.AreEqual("False", (string?)inset.Attribute("IsHitTestVisible"));
        Assert.IsTrue(inset.ElementsAfterSelf().Any(e => e.Name.LocalName == "ContentPresenter"));
        var hover = part.Descendants().Single(e => (string?)e.Attribute("Property") == "IsMouseOver");
        foreach (var (name, property, brush) in new[] {
            ("Hit", "Background", "Fill"), ("Hit", "BorderBrush", "Stroke"), ("HoverInset", "BorderBrush", "Inset") })
        {
            var setter = hover.Elements().Single(e => (string?)e.Attribute("TargetName") == name &&
                (string?)e.Attribute("Property") == property);
            Assert.AreEqual("{DynamicResource AfSettingsPreviewHover" + brush + "Brush}", (string?)setter.Attribute("Value"));
        }
    }

    [STATestMethod]
    [DataRow("AfSettingsCompactOptionStyle", "AfSettingsOptionFocusVisualStyle", "Segment", 12)]
    [DataRow("AfSettingsVisualOptionStyle", "AfSettingsVisualOptionFocusVisualStyle", "OptionTile", 14)]
    public void Bug294_FocusTracksChangesToTheSelectedRadioButtonWithoutRefocusing(
        string radioStyle, string focusStyle, string faceName, int radius)
    {
        var style = Style("Resources/SettingsComponentResources.xaml", radioStyle);
        var focus = style.Elements().Single(e => (string?)e.Attribute("Property") == "FocusVisualStyle");
        Assert.AreEqual("{DynamicResource " + focusStyle + "}", (string?)focus.Attribute("Value"));

        var target = new RadioButton();
        target.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AFMediaBar;component/Resources/SettingsComponentResources.xaml", UriKind.Relative)
        });
        target.Style = (Style)target.FindResource(radioStyle);
        target.ApplyTemplate();
        var face = (Border)target.Template.FindName(faceName, target);
        var adorner = new FocusAdorner(target);
        var frame = adorner.Frame;
        frame.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AFMediaBar;component/Resources/SettingsAppearanceResources.xaml", UriKind.Relative)
        });
        frame.Style = (Style)frame.FindResource(focusStyle);
        frame.ApplyTemplate();
        var outline = (Border)VisualTreeHelper.GetChild(frame, 0);
        var inset = (Border)outline.Child;
        Assert.AreEqual(new CornerRadius(radius), outline.CornerRadius);
        Assert.AreEqual(face.CornerRadius, outline.CornerRadius);
        Assert.AreEqual(new CornerRadius(radius - 2), inset.CornerRadius);
        Assert.IsFalse(outline.IsHitTestVisible);
        foreach (bool highContrast in new[] { true, false, true })
        {
            SettingsGlassPalette.ApplyWorkspace(frame.Resources, Colors.Gray, Colors.Yellow, dark: true, highContrast);
            foreach (bool selected in new[] { false, true, false })
            {
                target.IsChecked = selected;
                frame.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                Assert.AreSame(frame.Resources["AfSettingsFocusBrush"], outline.BorderBrush);
                Assert.AreSame(highContrast && selected ? SystemColors.HighlightTextBrush : Brushes.Transparent, inset.BorderBrush);
            }
        }
    }

    // 模拟 WPF 焦点层中的父子关系，无需打开系统窗口。 / Model the focus visual tree without opening a window.
    private sealed class FocusAdorner : Adorner
    {
        internal Control Frame { get; } = new();

        internal FocusAdorner(UIElement target) : base(target) => AddVisualChild(Frame);

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => index == 0 ? Frame : throw new ArgumentOutOfRangeException(nameof(index));
    }
}
