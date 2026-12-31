using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class SettingsAppearanceInputTests
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint handle, int message, nint key, nint point);

    private static readonly XName NameKey = XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml");
    private static XDocument Shell() => XDocument.Load(Path.Combine(AppContext.BaseDirectory,
        "../../../../../src/AFMediaBar/Views/Windows/SettingsWindow.xaml"));

    private static Grid Caption()
    {
        _ = Application.ResourceAssembly;
        var window = Shell();
        XElement Part(string id) => window.Descendants().Single(e => (string?)e.Attribute(NameKey) == id);
        Part("QuickAppearance").Attribute("Click")!.Remove();
        return (Grid)XamlReader.Parse($"""
            <Grid xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                  xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Height="84" VerticalAlignment="Top"
                  UseLayoutRounding="True">
                <Grid.Resources>
                    <ResourceDictionary Source="/AFMediaBar;component/Resources/SettingsCaption.xaml" />
                </Grid.Resources>
                {Part("TitleBar")}
                {Part("QuickAnchor")}
            </Grid>
            """);
    }

    [STATestMethod, TestCategory("BUG-1422")]
    public void Bug1422_NativeCaptionLeavesQuickAppearanceToTheClient()
    {
        var row = Caption();
        var title = (Wpf.Ui.Controls.TitleBar)row.FindName("TitleBar");
        var button = (Wpf.Ui.Controls.Button)row.FindName("QuickAppearance");
        title.WndProcInvoked += (_, e) => SettingsWindow.RouteAppearanceButton(button, e);
        var window = new Wpf.Ui.Controls.FluentWindow
        {
            ExtendsContentIntoTitleBar = true, ShowActivated = false, ShowInTaskbar = false, Topmost = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -21000, Width = 940, Height = 440,
            Template = (ControlTemplate)XamlReader.Parse("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Window">
                    <AdornerDecorator><ContentPresenter Content="{TemplateBinding Content}" /></AdornerDecorator>
                </ControlTemplate>
                """),
            Content = row
        };
        try
        {
            window.Show();
            window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
            var hwnd = new WindowInteropHelper(window).Handle;
            int Hit(FrameworkElement element, double x = .5, double y = .5)
            {
                var point = element.PointToScreen(new Point(x * element.ActualWidth, y * element.ActualHeight));
                var packed = ((int)Math.Round(point.Y) << 16) | ((int)Math.Round(point.X) & 65535);
                return (int)SendMessage(hwnd, 0x84, 0, packed);
            }

            Assert.AreEqual(2, Hit(title), "Blank caption must still drag");
            Assert.AreEqual(1, Hit(button), "Quick appearance center");
            Assert.AreEqual(1, Hit(button, .08), "Left padding");
            Assert.AreEqual(1, Hit(button, .92), "Right padding");
            foreach (var x in new[] { .08, .5, .92 })
            {
                var center = button.TranslatePoint(new Point(button.ActualWidth * x, button.ActualHeight / 2), row);
                var target = row.InputHitTest(center) as DependencyObject;
                Assert.IsTrue(target == button || target is not null && button.IsAncestorOf(target), $"WPF client hit at {x}");
            }
            int clicks = 0;
            button.Click += (_, _) => clicks++;
            button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(button)!, Environment.TickCount, Key.Enter)
            {
                RoutedEvent = Keyboard.KeyDownEvent
            });
            Assert.AreEqual(1, clicks, "Enter should still activate the real WPF button");
            foreach (var (part, expected) in new[] { ("PART_MinimizeButton", 8), ("PART_MaximizeButton", 9), ("PART_CloseButton", 20) })
                Assert.AreEqual(expected, Hit((FrameworkElement)title.Template.FindName(part, title)), part);
            row.LayoutTransform = new ScaleTransform(.8, .8);
            window.UpdateLayout();
            Assert.AreEqual(1, Hit(button), "The small work-area transform must follow the WPF button");
            Assert.AreEqual(2, Hit(title));
            button.IsHitTestVisible = false;
            Assert.AreEqual(2, Hit(button));
            Assert.IsFalse(window.IsActive);
        }
        finally { window.Close(); }
    }

    [STATestMethod, TestCategory("BUG-1423")]
    public void Bug1423_AboutMarkPaintsBeforeAndAfterAThemeChangeWithoutAWindowResource()
    {
        _ = Application.ResourceAssembly;
        var resources = new ResourceDictionary
        {
            Source = new Uri("/AFMediaBar;component/Resources/SettingsDiagrams.xaml", UriKind.Relative)
        };
        var mark = new System.Windows.Shapes.Rectangle { Width = 40, Height = 40, Style = (Style)resources["AfSettingsBrandMark"] };
        var host = new Grid { Children = { mark } };
        VisualTreeHelper.SetRootDpi(host, new DpiScale(2, 2));
        foreach (var dark in new[] { false, true, false })
        {
            host.Resources = SettingsGlassPalette.CreateWindowGlass(dark, false);
            host.Measure(new Size(40, 40));
            host.Arrange(new Rect(0, 0, 40, 40));
            host.UpdateLayout();
            var source = (BitmapSource)((ImageBrush)mark.OpacityMask).ImageSource;
            Assert.IsTrue(source.IsFrozen && source.PixelWidth >= 80, $"Expected a sharp source for a 192-DPI mark. Actual width {source.PixelWidth}");
            var image = new RenderTargetBitmap(80, 80, 192, 192, PixelFormats.Pbgra32);
            image.Render(host);
            var pixels = new uint[80 * 80];
            image.CopyPixels(pixels, 80 * 4, 0);
            var ink = pixels.Where(p => (p >> 24) > 180).ToArray();
            Assert.IsTrue(ink.Length is > 600 and < 5400, $"dark={dark} visible pixels={ink.Length}");
            Assert.AreEqual(dark, ink.Average(p => (p >> 8) & 255) > 128);
        }
    }

    [STATestMethod, TestCategory("BUG-1424")]
    public void Bug1424_NavigationDrawsFocusOnlyForKeyboardNavigation()
    {
        var window = Shell();
        var category = window.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Key" && a.Value == "SettingsCategory"));
        Assert.AreEqual("{DynamicResource AfSettingsCardFocusVisualStyle}", (string?)category.Elements()
            .Single(e => (string?)e.Attribute("Property") == "FocusVisualStyle").Attribute("Value"));
        var tab = window.Descendants().Single(e => (string?)e.Attribute(NameKey) == "Tab");
        Assert.IsFalse(tab.Parent!.Descendants().Any(e => (string?)e.Attribute("Property") == "IsKeyboardFocused"));

        // Render the separate FocusVisualStyle used by WPF keyboard navigation.
        // A mouse selection gets only the tab template, not this extra adorner.
        _ = Application.ResourceAssembly;
        var resources = new ResourceDictionary
        {
            Source = new Uri("/AFMediaBar;component/Resources/SettingsAppearanceResources.xaml", UriKind.Relative)
        };
        var adorner = new Control { Style = (Style)resources["AfSettingsCardFocusVisualStyle"] };
        VisualTreeHelper.SetRootDpi(adorner, new DpiScale(2, 2));
        foreach (bool dark in new[] { false, true })
        {
            adorner.Resources = SettingsGlassPalette.CreateWindowGlass(dark, false);
            adorner.Measure(new Size(170, 40));
            adorner.Arrange(new Rect(0, 0, 170, 40));
            adorner.UpdateLayout();
            var image = new RenderTargetBitmap(340, 80, 192, 192, PixelFormats.Pbgra32);
            image.Render(adorner);
            var pixels = new uint[340 * 80];
            image.CopyPixels(pixels, 340 * 4, 0);
            Assert.IsTrue((pixels[170] >> 24) > 128, "Keyboard focus has a visible top stroke");
            Assert.AreEqual(0u, pixels[0], "Outside the rounded corner");
            Assert.AreEqual(0u, pixels[40 * 340 + 170], "The focus ring must not cover the label");
        }
    }
}
