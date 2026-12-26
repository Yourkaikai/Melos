using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using AFMediaBar.Classes.Services;
using AFMediaBar.Components;
using AFMediaBar.Resources;
using AFMediaBar.Views.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>验证设置搜索的定位与翻页边界。 / Checks settings search placement and page navigation.</summary>
[TestClass]
public sealed class SettingsSearchPopupTests
{
    [TestMethod]
    public void Bug277_SearchPopupFollowsTheWholeSurfaceAndObservesResultReflow()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/SettingsWindow.xaml"));
        var settings = XDocument.Load(path);
        XElement Named(XContainer parent, string name) =>
            parent.Descendants().Single(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == name));
        var surface = Named(settings, "SearchSurface");
        var panel = surface.Descendants().Single(e => e.Name.LocalName == "SettingsSearchPanel");
        Named(panel, "SearchInput");
        Named(panel, "BrowseSections");

        var popup = Named(settings, "SearchPopup");
        Assert.AreEqual("Bottom", (string?)popup.Attribute("Placement"));
        Assert.AreEqual("{Binding ElementName=SearchSurface}", (string?)popup.Attribute("PlacementTarget"));
        var results = Named(popup, "SearchResults");
        Assert.AreEqual("OnSearchViewportChanged", (string?)results.Attribute("ScrollViewer.ScrollChanged"));
        var viewer = results.Descendants().Single(e => e.Name.LocalName == "ScrollViewer");
        Assert.AreEqual("True", (string?)viewer.Attribute("CanContentScroll"));
        Assert.AreEqual("False", (string?)viewer.Attribute("Focusable"));
    }

    [STATestMethod]
    public void RecycledSearchRowsExposeTheCurrentTitleAndSubtitleToAutomation()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/SettingsWindow.xaml"));
        var list = XDocument.Load(path).Descendants()
            .Single(e => e.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "SearchResults"));
        var ns = list.Name.Namespace;
        var style = list.Element(ns + "ListBox.ItemContainerStyle")!.Element(ns + "Style")!;
        var bindings = style.Elements(ns + "Setter").Where(setter =>
            (string?)setter.Attribute("Property") is "AutomationProperties.Name" or "AutomationProperties.HelpText");
        var isolated = new XElement(ns + "Style", new XAttribute("TargetType", "ListBoxItem"), bindings);
        var row = new ListBoxItem { Style = (Style)System.Windows.Markup.XamlReader.Parse(isolated.ToString()) };
        var peer = UIElementAutomationPeer.CreatePeerForElement(row)!;
        foreach (var item in new[] { new { Title = "Product information", Subtitle = "About" },
                                    new { Title = "卡片布局", Subtitle = "显示模式" } })
        {
            row.DataContext = item;
            row.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.AreEqual(item.Title, peer.GetName());
            Assert.AreEqual(item.Subtitle, peer.GetHelpText());
        }
    }

    [TestMethod]
    public void CancelSearchReturnsToTheHeadingOrCurrentPageBeforeTheNavigationContainer()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/SettingsWindow.xaml.cs"));
        var source = File.ReadAllText(path);
        var cancel = source[source.IndexOf("private void CancelSearch()", StringComparison.Ordinal)..];
        int heading = cancel.IndexOf("RestoreGroupTitle(previous)", StringComparison.Ordinal);
        int page = cancel.IndexOf("RootNavigation.SelectedItem", StringComparison.Ordinal);
        int fallback = cancel.IndexOf("RootNavigation.Focus()", StringComparison.Ordinal);
        Assert.IsTrue(heading >= 0 && page > heading && fallback > page);
    }

    [STATestMethod]
    [DataRow("About.Product.Group")]
    [DataRow("Sponsor.More.Group")]
    public void ReadOnlyGroupHeadingUsesOnlyTheSearchOutline(string key)
    {
        var group = new SettingsGroup { Header = Translations.Get(key), Content = new TextBlock { Text = "Melos" } };
        group.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AFMediaBar;component/Resources/SettingsComponentResources.xaml", UriKind.Relative)
        });
        var scroll = new ScrollViewer { Content = new StackPanel { Children = { group } } };
        var host = new AdornerDecorator { Child = scroll };
        var strip = new SettingsGroupStrip { Target = scroll };
        host.Measure(new Size(260, 200));
        host.Arrange(new Rect(0, 0, 260, 200));
        host.UpdateLayout();

        var title = (TextBlock)group.Template.FindName("GroupTitle", group);
        var size = title.RenderSize;
        strip.RevealSearchHit(SettingsSearchIndex.FindTarget(key)!.Value);
        host.UpdateLayout();
        var outline = AdornerLayer.GetAdornerLayer(title)!.GetAdorners(title)!.Single();
        var frame = VisualTreeHelper.GetDrawing(outline)!.Bounds;
        Assert.IsNull(title.FocusVisualStyle);
        Assert.AreEqual(size, title.RenderSize);
        Assert.IsFalse(outline.IsHitTestVisible);
        Assert.IsTrue(frame.Left < 0 && frame.Top < 0 && frame.Right > size.Width && frame.Bottom > size.Height);
    }

    [STATestMethod]
    public void Bug278_PagingUsesCompleteItemsAndTracksFontAndHeightChanges()
    {
        var list = new ListBox { SelectedIndex = -1 };
        ScrollViewer.SetCanContentScroll(list, true);
        for (int i = 0; i < 8; i++) list.Items.Add(new ListBoxItem { Height = 32, Content = i.ToString() });
        list.SelectedIndex = 0;
        void Layout(double height)
        {
            list.Measure(new Size(280, height));
            list.Arrange(new Rect(0, 0, 280, height));
            list.UpdateLayout();
            list.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        Layout(174);
        var viewer = Descendants(list).OfType<ScrollViewer>().First();
        Assert.AreEqual(5d, viewer.ViewportHeight);
        Assert.IsTrue(SettingsWindow.PageSearchResults(list, Key.PageDown, ModifierKeys.None, true));
        Assert.AreEqual(5, list.SelectedIndex);

        foreach (ListBoxItem row in list.Items) row.Height = 56;
        Layout(125);
        Assert.AreEqual(2d, viewer.ViewportHeight);
        Assert.IsTrue(SettingsWindow.PageSearchResults(list, Key.PageUp, ModifierKeys.None, true));
        Assert.AreEqual(3, list.SelectedIndex);

        list.SelectedIndex = 6;
        Assert.IsTrue(SettingsWindow.PageSearchResults(list, Key.PageDown, ModifierKeys.None, true));
        Assert.AreEqual(7, list.SelectedIndex);
        list.SelectedIndex = 1;
        Assert.IsTrue(SettingsWindow.PageSearchResults(list, Key.PageUp, ModifierKeys.None, true));
        Assert.AreEqual(0, list.SelectedIndex);
    }

    [STATestMethod]
    public void Bug278_ImeAndEditingKeysAndSingleResultRemainWithTheInput()
    {
        var list = new ListBox { Items = { "first", "second" }, SelectedIndex = 1 };
        foreach (var key in new[] { Key.ImeProcessed, Key.Home, Key.End, Key.Tab, Key.System, Key.Enter, Key.Escape })
            Assert.IsFalse(SettingsWindow.PageSearchResults(list, key, ModifierKeys.None, true), key.ToString());
        foreach (var modifiers in new[] { ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Shift })
            Assert.IsFalse(SettingsWindow.PageSearchResults(list, Key.PageUp, modifiers, true), modifiers.ToString());
        Assert.IsFalse(SettingsWindow.PageSearchResults(list, Key.PageUp, ModifierKeys.None, false));
        Assert.AreEqual(1, list.SelectedIndex);
        list.Items.RemoveAt(1);
        Assert.IsFalse(SettingsWindow.PageSearchResults(list, Key.PageDown, ModifierKeys.None, true));
        list.Items.Clear();
        Assert.IsFalse(SettingsWindow.PageSearchResults(list, Key.PageUp, ModifierKeys.None, true));
    }

    [STATestMethod]
    public void Bug722_ClickOutsideSearchSurfaceOrPopupDismissesWithoutBreakingInternalTargets()
    {
        var searchInput = new TextBox { Focusable = true };
        var browseButton = new Button { Focusable = false, Content = new TextBlock { Text = "分组" } };
        var searchSurface = new Border
        {
            Child = new StackPanel { Children = { searchInput, browseButton } }
        };
        var popupItem = new TextBlock { Text = "外观" };
        var popupChild = new Border { Child = popupItem };
        var blankBackground = new Border();
        var blankRun = new Run("空白标题");
        var blankLabel = new TextBlock(blankRun);
        var outsideButton = new Button { Focusable = true, Content = "确认" };
        var root = new StackPanel { Children = { searchSurface, blankBackground, blankLabel, outsideButton } };

        // Clicking inside SearchSurface (TextBox, BrowseSections, or nested visual text) or Popup.Child keeps the popup open.
        Assert.IsTrue(SettingsWindow.IsSearchPopupOrigin(searchInput, searchSurface, popupChild));
        Assert.IsTrue(SettingsWindow.IsSearchPopupOrigin(browseButton, searchSurface, popupChild));
        Assert.IsTrue(SettingsWindow.IsSearchPopupOrigin((DependencyObject)browseButton.Content, searchSurface, popupChild));
        Assert.IsTrue(SettingsWindow.IsSearchPopupOrigin(popupChild, searchSurface, popupChild));
        Assert.IsTrue(SettingsWindow.IsSearchPopupOrigin(popupItem, searchSurface, popupChild));

        // Clicking blank background, non-Visual Run content, or an outside button must dismiss the popup.
        Assert.IsFalse(SettingsWindow.IsSearchPopupOrigin(blankBackground, searchSurface, popupChild));
        Assert.IsFalse(SettingsWindow.IsSearchPopupOrigin(blankRun, searchSurface, popupChild));
        Assert.IsFalse(SettingsWindow.IsSearchPopupOrigin(outsideButton, searchSurface, popupChild));
        Assert.IsFalse(SettingsWindow.IsSearchPopupOrigin(null, searchSurface, popupChild));

        // Source-level guard: SettingsWindow keeps deferred CancelSearch (never Keyboard.ClearFocus, which kills Ctrl+F),
        // non-client caption CancelSearch, and logical FocusManager cleanup on Deactivated so Alt+Tab never re-opens the popup.
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "../../../../../src/AFMediaBar/Views/Windows/SettingsWindow.xaml.cs"));
        var source = File.ReadAllText(path);
        StringAssert.Contains(source, "protected override void OnPreviewMouseDown(MouseButtonEventArgs e)");
        StringAssert.Contains(source, "protected override void OnDeactivated(EventArgs e)");
        StringAssert.Contains(source, "IsSearchPopupOrigin(origin, SearchSurface, SearchPopup.Child)");
        StringAssert.Contains(source, "FocusManager.SetFocusedElement(this, target)");
        StringAssert.Contains(source, "nonClientRightDown");
        var deactivated = source[source.IndexOf("protected override void OnDeactivated(EventArgs e)", StringComparison.Ordinal)..];
        deactivated = deactivated[..deactivated.IndexOf("internal static bool IsSearchPopupOrigin", StringComparison.Ordinal)];
        Assert.IsFalse(deactivated.Contains("if (!SearchPopup.IsOpen) return;", StringComparison.Ordinal),
            "OnDeactivated must still clear logical focus from SearchInput when WM_KILLFOCUS closed SearchPopup first.");
        Assert.IsFalse(source.Contains("Keyboard.ClearFocus()", StringComparison.Ordinal),
            "Keyboard.ClearFocus() detaches WPF keyboard routing and breaks Ctrl+F/Tab on SettingsWindow.");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
