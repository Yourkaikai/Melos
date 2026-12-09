using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Pages;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class NativeSettingsSearchFocusProbe
{
    private const ushort Control = 0x11, F = 0x46, Return = 0x0D, Esc = 0x1B, Tab = 0x09, Down = 0x28, Up = 0x26;
    private const string FontName = "MediaTextSizeSlider";
    private SettingsWindow _window = null!;
    private TextBox _search = null!;
    private ListBox _results = null!;
    private Popup _popup = null!;
    private readonly List<string> _failures = [];
    public TestContext TestContext { get; set; } = null!;

    [STATestMethod]
    public void NativeSearchCommitFollowsResultAndNeverChangesASetting()
    {
        Assert.AreEqual("github-hosted", Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT"));
        Assert.AreEqual("refs/heads/qa/settings-search-focus-20261209", Environment.GetEnvironmentVariable("GITHUB_REF"));
        Assert.IsTrue(Environment.UserInteractive && Process.GetCurrentProcess().SessionId > 0);
        var previous = SettingsManager.Current;
        var app = new App();
        app.InitializeComponent();
        app.Startup -= typeof(App).GetMethod("OnStartup", BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.DeclaredOnly,
            null,[typeof(object),typeof(StartupEventArgs)],null)!.CreateDelegate<StartupEventHandler>(app);
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var localization = App.Services.GetRequiredService<LocalizationService>();
        try
        {
            SettingsManager.Current = new AppSettings();
            SettingsManager.SetTaskbarExperienceSettings(SettingsManager.Current.TaskbarExperience with { MediaFontSizePercent = 100 });
            var original = SettingsManager.Current.TaskbarExperience;
            localization.Apply(InterfaceLanguage.SimplifiedChinese);
            _window = App.Services.GetRequiredService<SettingsWindow>();
            _window.Left = 22;
            _window.Top = 23;
            _window.ShowActivated = true;
            _window.Show();
            _window.Activate();
            Pump(700);
            GuardInput();
            _search = (TextBox)_window.FindName("SearchInput");
            _results = (ListBox)_window.FindName("SearchResults");
            _popup = (Popup)_window.FindName("SearchPopup");
            Assert.IsTrue(Visuals(_window).OfType<DisplayModesPage>().Any(e=>e.IsVisible), "Use the actual native settings landing page.");

            Check("collapsed native heading", () =>
            {
                const string destination = "胶囊内容";
                var group = Group(destination);
                var expander = (Expander)group.Template.FindName("GroupExpander", group);
                Assert.IsFalse(expander.IsExpanded, "Fixture must start with the actual native foldout collapsed.");
                BeginSearch(destination);
                Assert.IsFalse(expander.IsExpanded, "Typing must not navigate or expand.");
                Key(Return); Pump(520);
                Assert.IsTrue(expander.IsExpanded, "Explicit keyboard commit must reveal the original foldout.");
                Assert.IsFalse(_popup.IsOpen);
                expander.ApplyTemplate();
                var header = (ToggleButton)expander.Template.FindName("HeaderSite", expander);
                AssertFocus(header, destination);
                // Inject a second key-down before releasing: never toggle the revealed foldout just by holding Enter.
                BeginSearch(destination);
                KeyState(Return, false); Pump(300);
                KeyState(Return, false); Pump(80);
                KeyState(Return, true); Pump(120);
                Assert.IsTrue(expander.IsExpanded, "Repeat of the commit key toggled the original foldout.");
                AssertFocus(header, destination);
                Key(Return); Pump(225);
                Assert.IsFalse(expander.IsExpanded, "A genuinely new Enter on the original disclosure must remain native.");
                Key(0x20); Pump(220);
                Assert.IsTrue(expander.IsExpanded, "Original Space still operates the disclosure.");
            });

            Check("type and clear with no commit", () =>
            {
                var page=VisiblePage();
                BeginSearch("字号");
                Assert.AreSame(page,VisiblePage(), "Typing alone must not navigate.");
                Assert.IsTrue(_search.IsKeyboardFocused);
                Key(Control,0x41); Key(0x08); Pump(230);
                Assert.AreEqual("",_search.Text);
                Assert.AreEqual(0,_results.Items.Count);
                Assert.IsFalse(_popup.IsOpen);
                Assert.IsTrue(_search.IsKeyboardFocused,"Clearing a query must not transfer keyboard focus.");
                Assert.AreSame(page,VisiblePage(),"Clearing a query must not navigate.");
            });

            Check("old font route", () => Index("字号", "媒体文字大小", "胶囊内容"));
            Check("Chinese font destination", () => Font("字号", "媒体文字大小"));
            Check("repeat, cross-language alias", () => Font("font size", "媒体文字大小"));
            Check("Escape, reopening, no hit", () =>
            {
                BeginSearch("胶囊内容");
                var focusedPage = VisiblePage();
                Key(Esc); Pump(170);
                Assert.IsFalse(_popup.IsOpen, "Escape must close the popup.");
                Assert.AreEqual("胶囊内容", _search.Text, "Escape retains the original query.");
                Assert.AreSame(focusedPage, VisiblePage(), "Cancel must not navigate.");
                Assert.IsFalse(_search.IsKeyboardFocused, "Preserve native Escape returning focus from search.");
                Key(Control,F); Pump(170);
                Assert.IsTrue(_search.IsKeyboardFocused);
                Assert.AreEqual("胶囊内容", _search.SelectedText, "Ctrl+F must return to the retained query.");
                Type("unmatched-qrwkjx-94"); Pump(210);
                Assert.AreEqual(0, _results.Items.Count);
                Key(Return); Pump(180);
                Assert.IsTrue(_search.IsKeyboardFocused);
                Assert.AreSame(focusedPage, VisiblePage(), "An unmatched Enter must not use the previous selection.");
            });

            localization.Apply(InterfaceLanguage.English);
            Pump(270);
            Check("English index", () =>
            {
                Index("font size", "Media text size", "Capsule content");
                Index("字号", "Media text size", "Capsule content");
                Index("Media text size", "Media text size", "Capsule content");
                var pageHits = SettingsSearchPolicy.Search("Appearance", SettingsSearchIndex.Entries);
                Assert.IsFalse(pageHits.Any(x=>x.Title=="Media text size"), "A generic page result list must not gain extra control rows.");
            });
            Check("English native slider via Chinese alias", () => Font("字号", "Media text size"));
            Check("browse then commit non-first plain heading", () =>
            {
                BeginSearch("Appearance");
                var hits = SettingsSearchPolicy.Search(_search.Text, SettingsSearchIndex.Entries);
                var index = hits.ToList().FindIndex(h=>h.Page==SettingsPageKey.Appearance && h.Title=="Media bar text");
                Assert.IsTrue(index>0, "The test must commit a non-first result.");
                var priorPage=VisiblePage();
                for (int i=0; i<index; ++i) Key(Down);
                Pump(250);
                Assert.AreEqual(index, _results.SelectedIndex);
                Assert.AreSame(priorPage, VisiblePage());
                Assert.IsTrue(_search.IsKeyboardFocused && _popup.IsOpen, "Browsing must not transfer focus.");
                Key(Up); Pump(100);
                Assert.AreEqual(index-1, _results.SelectedIndex);
                Key(Down); Pump(100);
                Assert.AreEqual(index, _results.SelectedIndex);
                Key(Return); Pump(490);
                var group=Group("Media bar text");
                Assert.IsTrue(Keyboard.FocusedElement is TextBlock, "A group-only hit must land on its own motionless heading, not an unrelated slider.");
                var heading=(TextBlock)Keyboard.FocusedElement;
                AssertFocus(heading, "Media bar text");
                Assert.IsTrue(group.IsKeyboardFocusWithin);
                Assert.IsFalse(KeyboardNavigation.GetIsTabStop(heading), "An explicit jump target must not become a new tab stop.");
                Key(Tab); Pump(185);
                Assert.IsTrue(group.IsKeyboardFocusWithin && !heading.IsKeyboardFocused, "Tab should lead on from the landing heading to the settings in its group.");
            });

            Check("English pointer commit", () =>
            {
                BeginSearch("Capsule content");
                ClickFirstSuggestion();
                Pump(500);
                var group=Group("Capsule content");
                Assert.IsTrue(group.Template.FindName("GroupExpander",group) is Expander { IsExpanded:true }, "Real pointer search must still reveal the correct group.");
                Assert.IsFalse(group.IsKeyboardFocusWithin, "Pointer search must not force keyboard focus on the destination.");
                Assert.AreEqual("", _search.Text);
                Assert.IsFalse(_popup.IsOpen);
            });

            localization.Apply(InterfaceLanguage.TraditionalChinese);
            Pump(270);
            Check("Traditional Chinese native slider", () =>
            {
                Index("字級","媒體文字大小","膠囊內容");
                Font("字級","媒體文字大小");
            });
            Assert.AreEqual(original, SettingsManager.Current.TaskbarExperience, "Search navigation changed taskbar settings.");
            if(_failures.Count>0) Assert.Fail(string.Join("\n",_failures));
        }
        finally
        {
            if(_window?.IsLoaded == true) _window.Close();
            SettingsManager.Current=previous;
        }
    }

    private void Check(string label, Action test)
    {
        try { test(); TestContext.WriteLine("PASS {0}",label); }
        catch(AssertFailedException e) { _failures.Add($"FAIL {label}: {e.Message}"); }
    }

    private void Index(string query, string label, string stale)
    {
        var hits=SettingsSearchPolicy.Search(query,SettingsSearchIndex.Entries);
        TestContext.WriteLine("Index {0} => {1}",query,string.Join(" | ",hits.Select(h=>$"{h.Page}:{h.Title}")));
        Assert.IsTrue(hits.Count>0);
        Assert.IsFalse(hits.Any(h=>h.Page==SettingsPageKey.DisplayModes && h.Title==stale),"Removed font setting must not continue pointing to the old capsule group.");
        Assert.AreEqual(SettingsPageKey.Appearance,hits[0].Page);
        Assert.AreEqual(label,hits[0].Title);
        Assert.AreEqual(1,hits.Count(h=>h.Title==label));
    }

    private void Font(string query, string label)
    {
        BeginSearch(query);
        Key(Return); Pump(550);
        var page=Visuals(_window).OfType<AppearancePage>().FirstOrDefault(e=>e.IsVisible);
        TestContext.WriteLine("Native font {0}: page={1}; focus={2}",query,VisiblePage().GetType().Name, FocusName());
        Assert.IsNotNull(page, "The font setting belongs to Appearance, not Capsule content.");
        var slider=page!.FindName(FontName) as Slider;
        Assert.IsNotNull(slider,"Use the real 80–125% setting control, never a notice or proxy.");
        AssertFocus(slider!,label);
        Assert.IsTrue(UIElementAutomationPeer.CreatePeerForElement(slider!) is SliderAutomationPeer);
        Assert.AreEqual(80d,slider!.Minimum);
        Assert.AreEqual(125d,slider.Maximum);
        Assert.AreEqual(5d,slider.TickFrequency);
        Assert.AreEqual(100d,slider.Value, "Enter must not mutate the slider.");
        Assert.IsFalse(_popup.IsOpen);
        Assert.AreEqual("",_search.Text);
        var scroller=Visuals(page).OfType<SettingsGroupStrip>().First().Target!;
        var r=slider.TransformToAncestor(scroller).TransformBounds(new Rect(slider.RenderSize));
        Assert.IsTrue(r.Y>=0 && r.Bottom<=scroller.ActualHeight+1, "The focused original slider must be within the viewport.");
    }

    private void BeginSearch(string text)
    {
        GuardInput();
        Key(Control,F); Pump(170);
        Assert.IsTrue(_search.IsKeyboardFocused,"Native Ctrl+F must return real keyboard focus to the original search input.");
        Key(0x08); Pump(70); // Ctrl+F selects all; ensure no retained query becomes a prefix.
        Type(text); Pump(240);
        Assert.AreEqual(text,_search.Text);
        Assert.IsTrue(_search.IsKeyboardFocused && _popup.IsOpen,"Typing must leave real focus in the open search.");
    }

    private static string FocusName() => (Keyboard.FocusedElement as FrameworkElement)?.Name ?? "(none)";
    private void AssertFocus(FrameworkElement target,string name)
    {
        var uiName=UIElementAutomationPeer.CreatePeerForElement(target)?.GetName();
        TestContext.WriteLine("Native destination: expected={0}; focus={1}; actual peer={2}",name,FocusName(),uiName);
        Assert.IsTrue(target.IsKeyboardFocused,$"Expected native destination {target.Name}; active focus={FocusName()}.");
        Assert.AreEqual(name,uiName,"The original localized label, not the query or the whole menu, names the target.");
    }
    private SettingsGroup Group(string title)=>Visuals(_window).OfType<SettingsGroup>().First(e=>e.IsVisible&&Equals(e.Header,title));
    private Page VisiblePage()=>Visuals(_window).OfType<Page>().First(e=>e.IsVisible);
    private static IEnumerable<DependencyObject> Visuals(DependencyObject node)
    {
        yield return node;
        for(int i=0,n=VisualTreeHelper.GetChildrenCount(node);i<n;i++)
            foreach(var child in Visuals(VisualTreeHelper.GetChild(node,i))) yield return child;
    }
    private void ClickFirstSuggestion()
    {
        GuardInput();
        var item = _results.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
        Assert.IsNotNull(item,"No rendered result to click.");
        var hwnd = (PresentationSource.FromVisual(item!) as HwndSource)?.Handle ?? IntPtr.Zero;
        var center = item!.PointToScreen(new Point(item.ActualWidth/2,item.ActualHeight/2));
        var point = new PixelPoint { X=(int)center.X, Y=(int)center.Y };
        Assert.IsTrue(hwnd!=IntPtr.Zero && GetAncestor(WindowFromPoint(point),2)==hwnd,"Pointer target must be the original search popup, not an unrelated window.");
        Assert.IsTrue(SetCursorPos(point.X,point.Y));
        Send([new Input{Type=0,Data=new Union{M=new MouseInput{Flags=2}}},
              new Input{Type=0,Data=new Union{M=new MouseInput{Flags=4}}}]);
    }
    private void GuardInput() =>
        Assert.AreEqual(new WindowInteropHelper(_window).Handle,GetForegroundWindow(),"The original settings HWND must own injected keyboard/pointer input.");

    private static void Pump(int ms)
    {
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer(DispatcherPriority.ApplicationIdle){ Interval=TimeSpan.FromMilliseconds(ms) };
        timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};
        timer.Start(); Dispatcher.PushFrame(frame);
    }
    private void Key(params ushort[] keys)
    {
        GuardInput();
        Send(keys.Select(k=>KeyboardInput(k,0,Extended(k)))
            .Concat(keys.Reverse().Select(k=>KeyboardInput(k,0,Extended(k)|2u))).ToArray());
    }
    private void KeyState(ushort key,bool up)
    {
        GuardInput();
        Send([KeyboardInput(key,0,Extended(key)|(up?2u:0u))]);
    }
    private void Type(string text)
    {
        GuardInput();
        Send(text.SelectMany(c=>new[]{KeyboardInput(0,c,4),KeyboardInput(0,c,6)}).ToArray());
    }
    private static uint Extended(ushort key) => key is Up or Down?1u:0u;
    private static Input KeyboardInput(ushort key,ushort scan,uint flags)=>new(){Type=1,Data=new Union{K=new KeyInput{VKey=key,Scan=scan,Flags=flags}}};
    private static void Send(Input[] inputs)=>
        Assert.AreEqual((uint)inputs.Length,SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<Input>()),"Windows refused actual input.");
    [DllImport("user32.dll")] private static extern uint SendInput(uint count,Input[] inputs,int size);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(PixelPoint p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr w,uint flags);
    [DllImport("user32.dll")] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetCursorPos(int x,int y);
    [StructLayout(LayoutKind.Sequential)] private struct PixelPoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)] private struct Input{public uint Type;public Union Data;}
    [StructLayout(LayoutKind.Explicit)] private struct Union{[FieldOffset(0)]public KeyInput K;[FieldOffset(0)]public MouseInput M;}
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput{public ushort VKey,Scan;public uint Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput{public int X,Y;public uint Data,Flags,Time;public UIntPtr Extra;}
}
