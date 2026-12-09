using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AFMediaBar;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class NativeCombinedA11yNarratorProbe
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Product = "6bf0e94fbb40593959c34a876f890b702b732535";
    private readonly List<string> _facts = [];
    private readonly List<string> _gaps = [];
    private static readonly Regex AllowedWords = new(@"(?i)显示同步歌词|隐藏同步歌词|同步歌词|歌词|媒体文字大小|Media text size|Search settings|更多卡片操作|专注模式|胶囊内容|搜索设置|字号|未选中|复选框|已选中|没有选中|按钮|搜索|控件|滚动|调整|滑块|弹出窗口|折叠|已展开|未展开|展开|潮汐备忘录|暮港声像|not checked|unchecked|\bchecked\b|check box|checkbox|button|edit|combo box|slider|group|selected|expanded|collapsed|Cobalt larch QA synthesis|Melos|blank|No item in focus");
    private const string Label = @"(?<!同步)(?<!面板)歌词";
    private const string On = @"(?i)(?<!not )(?<!un)\bchecked\b|(?<!未)(?<!没)已选中";
    private const string Off = @"(?i)\b(?:not checked|unchecked)\b|未选中|没有选中";
    private const ushort Insert = 0x2d, CapsLock = 0x14;
    private ushort _narratorKey = Insert;

    [STATestMethod]
    public void NativeNarratorOnTheExactCombinedFrontend()
    {
        Assert.AreEqual("github-hosted", Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT"));
        Assert.AreEqual("refs/heads/qa/ui-a11y-combined-v142-20261209", Environment.GetEnvironmentVariable("GITHUB_REF"));
        Assert.AreEqual(Product, Environment.GetEnvironmentVariable("MELOS_NARRATOR_PRODUCT"));
        Assert.AreEqual("true", Environment.GetEnvironmentVariable("MELOS_NARRATOR_CONTROL_PASS"));
        Assert.IsTrue(Environment.UserInteractive && Process.GetCurrentProcess().SessionId != 0);
        var directory = Environment.GetEnvironmentVariable("MELOS_NARRATOR_PROOF") ?? throw new InvalidOperationException("Isolated QA proof path required.");
        Directory.CreateDirectory(directory);
        if (ushort.TryParse(Environment.GetEnvironmentVariable("MELOS_NARRATOR_KEY"),out var key) && key is Insert or CapsLock) _narratorKey=key;
        var settingsOriginal = SettingsManager.Current;
        bool readerStarted = false;
        _facts.Add($"Product {Product}; OS {Environment.OSVersion.Version}; OS/process arch {RuntimeInformation.OSArchitecture}/{RuntimeInformation.ProcessArchitecture}; OS UI locale {CultureInfo.CurrentUICulture.Name}; Melos 简体中文; synthetic inputs/media only.");
        try
        {
            Assert.IsFalse(ReaderActive(), "Unexpected Narrator session before this scoped product check.");
            Key(0x5b,0x11,0x0d);
            readerStarted = true;
            for (int i=0;i<25&&!ReaderActive();i++) Pump(300);
            Assert.IsTrue(ReaderActive(), "Could not reopen stock Narrator for actual product output.");
            Pump(4000);

            SettingsManager.Current = new AppSettings();
            var app = new App();
            app.InitializeComponent();
            app.Startup -= typeof(App).GetMethod("OnStartup", Hidden | BindingFlags.DeclaredOnly,null,[typeof(object),typeof(StartupEventArgs)],null)!.CreateDelegate<StartupEventHandler>(app);
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            App.Services.GetRequiredService<LocalizationService>().Apply(InterfaceLanguage.SimplifiedChinese);

            Visit("Settings Simplified Chinese 字号", () => VerifySettings("字号", InterfaceLanguage.SimplifiedChinese, "MediaTextSizeSlider", "媒体文字大小"));
            Visit("Settings English font size", () => VerifySettings("font size", InterfaceLanguage.English, "MediaTextSizeSlider", "Media text size"));
            Visit("Settings explicit 胶囊内容", () => VerifySettings("胶囊内容", InterfaceLanguage.SimplifiedChinese, "HeaderSite", "胶囊内容"));
            Visit("Wide form", () => VerifyCard(app));
            if (_gaps.Count > 0) Assert.Fail(string.Join("; ",_gaps));
        }
        finally
        {
            if (readerStarted && ReaderActive()){Key(0x5b,0x11,0x0d);Pump(800);}
            try {Clipboard.Clear();}catch(ExternalException){}
            SettingsManager.Current = settingsOriginal;
            File.WriteAllLines(Path.Combine(directory,"native-narrator.txt"),_facts.Concat(_gaps.Select(x => "UNVERIFIED/FAIL: "+x)));
        }
    }

    private void Visit(string stage, Action action)
    {
        try{action();}catch (AssertFailedException e){_gaps.Add($"{stage}: {e.Message}");}
    }
    
    private void VerifyCard(App app)
    {
        var service=App.Services.GetRequiredService<MediaSessionService>();
        var track=MediaSnapshot.Disconnected with
        {
            IsConnected=true, IsPlaying=false, CanPlayPause=true, CanSeek=true, CanSkipPrevious=true, CanSkipNext=true,
            Title="潮汐备忘录", Artist="暮港声像", SourceId="Spotify.exe", SourceName="Spotify",
            Artwork=Album(), Position=6_010_026, Duration=9_998_262, PlaybackRate=1,TimelineUpdatedAt=DateTimeOffset.UtcNow,
            Lyrics=new LyricsResult("Synthetic",LyricsTextParser.Parse("[00:00.00]潮声",durationSeconds:196,filterInfoLines:false))
        };
        typeof(MediaSessionService).GetProperty(nameof(MediaSessionService.CurrentSnapshot))!.SetValue(service,track);
        var prefs=DesktopCardSettings.Default with {Style=DesktopCardStyle.FlagshipWidescreen,Scale=DesktopCardSettings.MinimumScale,LyricsVisible=true,IsOpen=true,Left=42,Top=44,Topmost=false};
        SettingsManager.SetDesktopCardSettings(prefs);
        var card=App.Services.GetRequiredService<DesktopMusicCardWindow>();
        try
        {
            card.ApplyDesktopCardSettings(prefs,reposition:false);
            Show(card,42,44);
            var apply=card.GetType().GetMethod("ApplySnapshot",Hidden)!;
            apply.Invoke(card,[track]);Pump(390);apply.Invoke(card,[track]);Pump(300);
            var h=new WindowInteropHelper(card).Handle;
            var lyric=(CheckBox)card.FindName("WideLyricsToggleButton");
            _facts.Add($"Live wide window available before focus: {card.ActualWidth:F0}×{card.ActualHeight:F0}, original HWND exists={h!=IntPtr.Zero}, actual foreground={h==GetForegroundWindow()}, WPF active={card.IsActive}, lyric focusable={lyric.Focusable}, visible={lyric.IsVisible}.");
            var peer=(CheckBoxAutomationPeer)(UIElementAutomationPeer.CreatePeerForElement(lyric)??throw new InvalidOperationException("Native CheckBox peer absent."));
            var controls=new[]{"WidePrevButton","WidePlayButton","WideNextButton"}.Select(n=>(ButtonBase)card.FindName(n)).ToArray();
            int transport=0;foreach(var control in controls) control.Click+=(_,_)=>transport++;
            Focus(lyric,card);
            Assert.AreEqual("歌词",peer.GetName(),"The exact live glyph must expose the stable independent localized Name.");
            _facts.Add($"Display peer (not speech): Name='{peer.GetName()}', HelpText='{peer.GetHelpText()}', checked={lyric.IsChecked}.");
            string initial=Capture(lyric,card,"Lyrics glyph focus",Label);
            if(!Regex.IsMatch(initial,Label))_gaps.Add("Playback card: no meaningful lyric name captured from Narrator at focused glyph.");

            int spaceArrivals=0,handledAtWindow=0;
            card.AddHandler(UIElement.PreviewKeyDownEvent,new KeyEventHandler((_,e)=>{
                if(e.Key==System.Windows.Input.Key.Space && lyric.IsKeyboardFocused){spaceArrivals++;if(e.Handled)handledAtWindow++;}
            }),true);
            foreach(bool target in new[]{false,true})
            {
                Key(0x20);
                Pump(620);
                Assert.AreEqual(target,lyric.IsChecked==true,"Real Space did not write the original confirmed lyric state.");
                Assert.AreEqual(target,SettingsManager.Current.DesktopCard.LyricsVisible);
                Assert.AreEqual("歌词",peer.GetName(),"Name must not change on the readback toggle.");
                string expected=target?On:Off;
                string transition=Capture(lyric,card,$"Lyrics actual Space → {(target?"checked":"not checked")}",expected);
                if(!Regex.IsMatch(transition,expected))_gaps.Add($"Lyric state changed to {target}, but Narrator speech did not confirm that state.");
            }
            Assert.IsTrue(spaceArrivals==2&&handledAtWindow==0&&transport==0&&!service.CurrentSnapshot.IsPlaying,
                "Space on the lyric control leaked to window playback or a transport button.");
            _facts.Add("The two native Spaces reached the original focused glyph; window preview left both unhandled, no transport Click and synthetic paused playback remained paused. No real media service.");
            var direct=(ButtonBase)card.FindName("WideFocusButton");
            var more=(ButtonBase)card.FindName("WideStyleButton");
            var popup=(Popup)card.FindName("StyleSwitcherPopup");
            var focus=(ButtonBase)card.FindName("PopFocusLaunchButton");
            Assert.IsTrue(more.IsVisible&&!direct.IsVisible&&GetSystemMetrics(80)==1,"Not the actual single-display narrow overflow control.");
            Focus(more,card);
            var moreSpoken=Capture(more,card,"More before opening","更多卡片操作");
            if(!moreSpoken.Contains("更多卡片操作"))_gaps.Add("Native More action: name not captured from Narrator.");
            Key(0x20);Pump(500);
            Assert.IsTrue(popup.IsOpen&&ReferenceEquals(popup.PlacementTarget,more)&&focus.IsVisible);
            Assert.AreEqual(484d, Math.Round(card.ActualWidth)); Assert.AreEqual(199d, Math.Round(card.ActualHeight));
            bool tabReached=false;
            for (int i=0;i<16;i++)
            {
                if(focus.IsKeyboardFocused){tabReached=true;break;}
                CheckInputWithin(card,(FrameworkElement)popup.Child);
                Key(0x09);Pump(140);
                if(!popup.IsOpen)break;
            }
            if(!tabReached)
            {
                _gaps.Add("More popup: did not reach Focus with real Tab; explicit WPF focus below is diagnostic, not a navigation pass.");
                Assert.IsTrue(popup.IsOpen);
                Focus(focus,card);
            }
            var focusSpoken=Capture(focus,card,"Focus before the action","专注模式");
            if(!focusSpoken.Contains("专注模式"))_gaps.Add("Native Focus action: name not captured from Narrator before activation.");
            Key(0x20);Pump(780);
            for(int i=0;i<18&&!app.Windows.OfType<FocusLyricsWindow>().Any(w=>w.IsVisible);i++)Pump(180);
            Assert.IsTrue(FocusLyricsWindow.IsOpen&&app.Windows.OfType<FocusLyricsWindow>().Any(w=>w.IsVisible&&new WindowInteropHelper(w).Handle!=IntPtr.Zero));
            Assert.IsTrue(card.IsVisible&&h==new WindowInteropHelper(card).Handle);
            _facts.Add($"Narrow {card.ActualWidth:F0}×{card.ActualHeight:F0}; original More -> native Focus, single desktop, WPF focus anchored More, Tab reached Focus={tabReached}, native Spaces; card HWND survived. No Focus HTML/audio claim.");
        }
        finally {FocusLyricsWindow.CloseCurrent();if(card.IsLoaded)card.Close();Pump(250);}
    }

    private void VerifySettings(string query,InterfaceLanguage locale,string requiredId,string name)
    {
        App.Services.GetRequiredService<LocalizationService>().Apply(locale);
        var w=App.Services.GetRequiredService<SettingsWindow>();
        try{
            Show(w,36,33);
            Key(0x11,0x46);Pump(350);
            var search=(TextBox)w.FindName("SearchInput");
            Assert.IsTrue(search.IsKeyboardFocused,"Real Ctrl+F did not focus original SearchInput.");
            Type(query);Pump(470);
            Assert.AreEqual(query,search.Text,"Win32 Unicode input did not type the exact query.");
            var results=(ListBox)w.FindName("SearchResults");
            Assert.IsTrue(results.SelectedItem is not null);
            CheckInputWithin(w,search);
            var before=CopyLast();
            Record(before,"automatic pre-Enter / last phrase",query+" search box, not a result");
            Key(0x0d);
            var samples=new List<string>();
            foreach(int delay in new[]{130,260,460,650}){
                Pump(delay);
                CheckInputWithin(w,search);
                var after=CopyLast();
                samples.Add(after);
                Record(after,$"automatic after-Enter ({delay}ms wait plus copy) / last phrase",query+" destination");
            }
            Assert.AreEqual("",search.Text,"Existing native query did not finish.");
            var focused=Keyboard.FocusedElement as FrameworkElement;
            Assert.IsTrue(focused is {IsVisible:true, IsKeyboardFocused:true},query+" did not reach a live visible keyboard target.");
            Assert.IsNotNull(focused);
            Assert.AreEqual(requiredId,focused.Name,query+" actual native focus landed on the wrong control.");
            if(requiredId=="MediaTextSizeSlider") Assert.IsInstanceOfType<Slider>(focused);
            else
            {
                var exactGroup=Visuals(w).OfType<SettingsGroup>().FirstOrDefault(g=>g.IsVisible&&g.Header?.ToString()=="胶囊内容");
                Assert.IsTrue(exactGroup?.Template?.FindName("GroupExpander",exactGroup) is Expander {IsExpanded:true} expander &&
                    ReferenceEquals(expander.Template.FindName("HeaderSite",expander),focused),
                    query+" must land on the actual header of the original expanded group, not another similarly named control.");
            }
            var peer=UIElementAutomationPeer.CreatePeerForElement(focused);
            Assert.AreEqual(name,peer?.GetName(),"Localized UIA metadata does not match the exact destination.");
            _facts.Add($"Real Ctrl+F / Win32 text / Enter {query} → visible focused original {requiredId}, localized Name (not speech)='{peer?.GetName()}'.");
            bool ScopeName(string phrase)=>phrase.Contains(name,StringComparison.OrdinalIgnoreCase) &&
                !Regex.IsMatch(phrase,"搜索设置|Search settings",RegexOptions.IgnoreCase);
            bool trueArrival=samples.Any(s=>s!=before&&ScopeName(s));
            if(!trueArrival){
                CheckInputWithin(w,focused);
                Key(_narratorKey,0x09);
                Pump(650);
                var manual=CopyLast();
                Record(manual,"explicit Narrator read current (not automatic)",query+" destination backup");
                _gaps.Add($"{query}: focus reached {requiredId}, but no fresh automatic spoken arrival label of {name} was captured.");
            }else{
                _facts.Add($"{query}: actual fresh automatic Narrator arrival matched '{name}'; not a query echo or a manually read label.");
            }
        }finally{if(w.IsLoaded)w.Close();Pump(250);}
    }

    private string Capture(FrameworkElement target,Window owner,string phase,string expected,bool allowReadCurrent=true)
    {
        CheckInputWithin(owner,target);
        var raw=CopyLast();
        if(Regex.IsMatch(raw,expected)||!allowReadCurrent){
            Record(raw,"automatic / last phrase",phase);
            return raw;
        }
        Record(raw,"automatic / last phrase",phase);
        Key(_narratorKey,0x09);Pump(670);
        raw=CopyLast(); Record(raw,"explicit Narrator read-current / last phrase",phase);
        return raw;
    }
    private void Record(string raw,string channel,string step)
    {
        var safe=AllowedWords.Matches(raw).Select(x=>x.Value).Take(20).ToArray();
        _facts.Add($"Actual Narrator {channel} {step}: supplied={raw.Length>0}, scoped tokens={(safe.Length==0?"(none)":string.Join(" / ",safe))}");
    }
    private string CopyLast()
    {
        var sentinel="MELOS_NULL_"+Guid.NewGuid().ToString("N");
        try{Clipboard.SetText(sentinel);}catch(ExternalException){return "";}
        var seq=GetClipboardSequenceNumber();
        Key(_narratorKey,0x11,0x58);
        for(int i=0;i<14;i++){
            Pump(55);
            if(seq==GetClipboardSequenceNumber()) continue;
            try{
                var s=Clipboard.GetText();
                if(!string.IsNullOrWhiteSpace(s)&&s!=sentinel&&s.Length<300) return s;
            }catch(ExternalException){}
        }
        return "";
    }

    private static IEnumerable<DependencyObject> Visuals(DependencyObject node)
    {
        yield return node;
        for(int i=0,n=VisualTreeHelper.GetChildrenCount(node);i<n;i++)
            foreach(var found in Visuals(VisualTreeHelper.GetChild(node,i)))yield return found;
    }
    private static void Show(Window w,double left,double top)
    {
        w.Left=left;w.Top=top;w.ShowActivated=true;w.Show();w.Activate();Pump(630);
        Assert.IsTrue(w.IsVisible&&GetForegroundWindow()==new WindowInteropHelper(w).Handle,"Product test could not obtain the expected input window.");
    }
    private void Focus(FrameworkElement e,Window owner)
    {
        Assert.IsTrue(e.IsVisible&&e.IsEnabled&&e.Focusable,"Original target not displayed/enabled/focusable: "+e.Name);
        for(int attempt=0;attempt<4;attempt++)
        {
            if(!InScope(owner,e))
            {
                if(ReferenceEquals(Window.GetWindow(e),owner)) owner.Activate();
                Pump(180);
            }
            if(InScope(owner,e))
            {
                Keyboard.Focus(e);
                Pump(275);
                if(e.IsKeyboardFocused&&InScope(owner,e)){
                    _facts.Add($"Scoped WPF starting focus proven on {e.Name} after {attempt+1} attempt(s); resulting actuations below use actual keys.");
                    return;
                }
            }
        }

        // The fixture can establish its own foreground with a real pointer click on a passive title,
        // never with a synthetic click on the checkbox or a direct product handler.
        if(owner is DesktopMusicCardWindow && owner.FindName("WideTitleText") is FrameworkElement title && title.IsVisible)
        {
            var p=title.PointToScreen(new Point(title.ActualWidth/2,title.ActualHeight/2));
            var pos=new WinPoint((int)p.X,(int)p.Y);
            var expected=new WindowInteropHelper(owner).Handle;
            var hit=WindowFromPhysicalPoint(pos);
            if(expected!=IntPtr.Zero&&(hit==expected||GetAncestor(hit,2)==expected)&&SetCursorPos(pos.X,pos.Y))
            {
                Pump(115);
                hit=WindowFromPhysicalPoint(pos);
                if(hit==expected||GetAncestor(hit,2)==expected){
                    Send([new Input{Type=0,Data=new Union{Mouse=new MouseInput{Flags=2}}},
                        new Input{Type=0,Data=new Union{Mouse=new MouseInput{Flags=4}}}]);
                    Pump(265);
                    if(InScope(owner,e)){
                        _facts.Add("A checked native pointer hit on the existing display-only card title established our foreground; no product control was pressed.");
                        Keyboard.Focus(e);Pump(260);
                        if(e.IsKeyboardFocused&&InScope(owner,e))return;
                    }
                }
            }
        }

        for(int i=0;i<22&&InScope(owner,e);i++)
        {
            if(e.IsKeyboardFocused){
                _facts.Add($"Actual scoped Tab navigation reached {e.Name} after {i} key(s).");
                return;
            }
            Key(0x09);Pump(145);
        }
        _facts.Add($"Focus setup scar on {e.Name}: desired={e.IsKeyboardFocused}; owner active={owner.IsActive}; owner/popup foreground={InScope(owner,e)}; visible/enabled/focusable={e.IsVisible}/{e.IsEnabled}/{e.Focusable}. No fallback invoked a production control.");
        Assert.Fail("WPF could not establish scope on the actual control "+e.Name);
    }
    private static bool InScope(Window owner,FrameworkElement visual)
    {
        var source=(PresentationSource.FromVisual(visual) as HwndSource)?.Handle??IntPtr.Zero;
        var root=new WindowInteropHelper(owner).Handle;
        var fore=GetForegroundWindow();
        return root!=IntPtr.Zero&&(fore==root||(source!=IntPtr.Zero&&fore==source));
    }
    private static void CheckInputWithin(Window owner,FrameworkElement visual) =>
        Assert.IsTrue(InScope(owner,visual),"Keyboard or clipboard shortcut would escape the exact lab windows.");
    private static bool ReaderActive()
    {
        int session=Process.GetCurrentProcess().SessionId;
        foreach(var p in Process.GetProcessesByName("Narrator"))
            using(p){if(p.SessionId==session)return true;}
        return false;
    }
    private static void Pump(int ms)
    {
        var f=new DispatcherFrame();
        var timer=new DispatcherTimer(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromMilliseconds(ms)};
        timer.Tick+=(_,_)=>{timer.Stop();f.Continue=false;};timer.Start();Dispatcher.PushFrame(f);
    }
    private static ImageSource Album()
    {
        var v=new DrawingVisual();
        using(var d=v.RenderOpen()) d.DrawRectangle(new SolidColorBrush(Color.FromRgb(39,45,62)),null,new Rect(0,0,512,512));
        var b=new RenderTargetBitmap(512,512,96,96,PixelFormats.Pbgra32);b.Render(v);b.Freeze();return b;
    }
    private static void Key(params ushort[] keys)
    {
        var items=new Input[keys.Length*2];
        for(int i=0;i<keys.Length;i++){
            var ext=keys[i] is 0x2d or 0x5b?1u:0u;
            items[i]=new Input {Type=1,Data=new Union {Key=new KeyInput { VKey=keys[i],Flags=ext }}};
            items[items.Length-i-1]=new Input {Type=1,Data=new Union {Key=new KeyInput { VKey=keys[i],Flags=ext|2u }}};
        }
        Send(items);
    }
    private static void Type(string text)
    {
        var items=text.SelectMany(c=>new []{
            new Input{Type=1,Data=new Union{Key=new KeyInput{Scan=c,Flags=4}}},
            new Input{Type=1,Data=new Union{Key=new KeyInput{Scan=c,Flags=6}}}}).ToArray();
        Send(items);
    }
    private static void Send(Input[] items)=>Assert.AreEqual((uint)items.Length,SendInput((uint)items.Length,items,Marshal.SizeOf<Input>()),
        "Windows did not receive actual keyboard events.");
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int flag);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPhysicalPoint(WinPoint point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h,uint flags);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [StructLayout(LayoutKind.Sequential)] private struct WinPoint {public int X,Y;public WinPoint(int x,int y){X=x;Y=y;}}
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern uint SendInput(uint count,Input[] events,int size);
    [StructLayout(LayoutKind.Sequential)] private struct Input {public uint Type;public Union Data;}
    [StructLayout(LayoutKind.Explicit)] private struct Union {[FieldOffset(0)]public KeyInput Key;[FieldOffset(0)]public MouseInput Mouse;}
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput {public ushort VKey,Scan;public uint Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Sequential)] private struct MouseInput {public int X,Y;public uint Data,Flags,Time;public UIntPtr Extra;}
}
