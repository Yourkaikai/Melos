using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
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
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

[TestClass, DoNotParallelize]
public sealed class NativeLyricsStableNameProbe
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Before = "cf8635c4af7c91af17d9aa0e19b22feea1a1f254";
    private const string After = "163049d36d0d06e361837400cc277127d3ee1586";
    private static readonly string[] PanelTransport = ["PreviousButton", "PlayButton", "NextButton"];
    private static readonly string[] WideTransport = ["WidePrevButton", "WidePlayButton", "WideNextButton"];
    private static readonly Lang[] Languages =
    [
        new(InterfaceLanguage.SimplifiedChinese, "歌词", "显示面板歌词", "隐藏面板歌词", "显示同步歌词", "隐藏同步歌词"),
        new(InterfaceLanguage.English, "Lyrics", "Show panel lyrics", "Hide panel lyrics", "Show synced lyrics", "Hide synced lyrics"),
        new(InterfaceLanguage.TraditionalChinese, "歌詞", "顯示面板歌詞", "隱藏面板歌詞", "顯示同步歌詞", "隱藏同步歌詞")
    ];
    private sealed record Lang(InterfaceLanguage Code,string Name,string PanelOff,string PanelOn,string CardOff,string CardOn);
    private readonly List<string> _facts = [];
    private readonly List<string> _pixels = [];
    private readonly List<string> _speechGaps = [];
    private string _directory = "";
    private bool _hasNewName, _narrator;
    private ushort _narratorKey = 0x2d;
    private bool _startedReader;
    private static readonly Regex SpokenTokens = new(@"(?i)隐藏同步歌词|显示同步歌词|隐藏面板歌词|显示面板歌词|同步歌词|面板歌词|歌词|复选框|未选中|没有选中|已选中|勾选|not checked|unchecked|\bchecked\b|check box|checkbox|Melos");

    [STATestMethod]
    public void SameNativeLyricsControlWithStableIdentity()
    {
        Assert.AreEqual("github-hosted", Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT"));
        Assert.AreEqual("refs/heads/qa/lyrics-name-live-proof-20261209",Environment.GetEnvironmentVariable("GITHUB_REF"));
        var product = Environment.GetEnvironmentVariable("MELOS_NAME_PATCH_PRODUCT");
        Assert.IsTrue(product is Before or After, "Only named immutable product SHAs may enter the probe.");
        _hasNewName = product == After;
        _narrator = Environment.GetEnvironmentVariable("MELOS_NARRATOR_CONTROL_PASS") == "true";
        if (_narrator) Assert.IsTrue(_hasNewName);
        if (ushort.TryParse(Environment.GetEnvironmentVariable("MELOS_NARRATOR_KEY"), out var key) && key is 0x2d or 0x14) _narratorKey = key;
        _directory = Environment.GetEnvironmentVariable("MELOS_NAME_PROOF_DIR") ?? throw new InvalidOperationException("Isolated test output directory missing.");
        Directory.CreateDirectory(_directory);
        _facts.Add($"Exact {product}; OS {Environment.OSVersion.Version}; OS/host arch {RuntimeInformation.OSArchitecture}/{RuntimeInformation.ProcessArchitecture}; initial OS UI locale {CultureInfo.CurrentUICulture.Name}; live Narrator requested={_narrator}; synthetic paused media only.");
        var saved = SettingsManager.Current;
        try
        {
            if (_narrator)
            {
                Assert.IsFalse(ReaderActive(), "Independent positive-control process must have exited.");
                Chord(0x5b, 0x11, 0x0d); _startedReader=true;
                for(int i=0;i<20&&!ReaderActive();i++) Pump(330);
                Assert.IsTrue(ReaderActive(), "Could not restart official Narrator in this same session.");
                Pump(3400);
            }
            SettingsManager.Current = new AppSettings();
            var app = new App();
            app.InitializeComponent();
            app.Startup -= typeof(App).GetMethod("OnStartup",Hidden|BindingFlags.DeclaredOnly,null,[typeof(object),typeof(StartupEventArgs)],null)!.CreateDelegate<StartupEventHandler>(app);
            app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            var language=App.Services.GetRequiredService<LocalizationService>();
            var service=App.Services.GetRequiredService<MediaSessionService>();
            var track= MediaSnapshot.Disconnected with
            {
                IsConnected=true, IsPlaying=false,CanPlayPause=true,CanSkipPrevious=true,CanSkipNext=true,CanSeek=true,
                Title="潮汐备忘录", Artist="暮港声像",SourceId="Spotify.exe",SourceName="Spotify", Position=32,Duration=196,
                PlaybackRate=1,TimelineUpdatedAt=DateTimeOffset.UnixEpoch, Artwork=Album(),
                Lyrics=new LyricsResult("Synthetic",LyricsTextParser.Parse("[00:08.00]潮退后的暗礁\n[00:17.00]沿海慢慢亮起来\n[00:39.00]夜还替我留着一盏灯",durationSeconds:196,filterInfoLines:false))
            };
            var snapshotProperty=typeof(MediaSessionService).GetProperty(nameof(MediaSessionService.CurrentSnapshot))!;
            void Seed()=>snapshotProperty.SetValue(service,track);
            foreach(var (shape,scale) in new[]{("expanded-normal",1d),("expanded-080",0.8d)})
            {
                if(_narrator) break; // ARM speech uses the previously verified wide-card route. The paired x64 job covers both panel shapes.
                language.Apply(InterfaceLanguage.SimplifiedChinese);
                var prefs=FullPanelPresentationSettings.Default with {LyricsVisible=true,PanelScale=scale,StayOpen=true,MotionIntensityPercent=100};
                SettingsManager.SetFullPanelPresentationSettings(prefs);
                Seed();
                var w=App.Services.GetRequiredService<TaskbarFullPanelWindow>();
                try {Exercise(w,shape,"PanelLyricsToggle",PanelTransport,true,language,service,track,
                    ()=>SettingsManager.Current.FullPanelPresentation.LyricsVisible);}
                finally {w.Close();Pump(180);}
            }
            foreach(var (shape,style,toggle,transport) in new[]{
                ("desktop-portrait",DesktopCardStyle.PortraitVinyl,"LyricsToggleButton",PanelTransport),
                ("desktop-wide",DesktopCardStyle.FlagshipWidescreen,"WideLyricsToggleButton",WideTransport)})
            {
                if(_narrator&&style!=DesktopCardStyle.FlagshipWidescreen) continue;
                language.Apply(InterfaceLanguage.SimplifiedChinese);
                var prefs=DesktopCardSettings.Default with {Style=style,LyricsVisible=true,Left=40,Top=48,Topmost=false};
                SettingsManager.SetDesktopCardSettings(prefs);
                Seed();
                var w=App.Services.GetRequiredService<DesktopMusicCardWindow>();
                try{
                    w.ApplyDesktopCardSettings(prefs,reposition:false);
                    Exercise(w,shape,toggle,transport,false,language,service,track,()=>SettingsManager.Current.DesktopCard.LyricsVisible);
                }finally {w.Close();Pump(180);}
            }
            if(_speechGaps.Count>0) Assert.Fail(string.Join("; ",_speechGaps));
        }
        finally
        {
            if(_startedReader&&ReaderActive()){Chord(0x5b,0x11,0x0d);Pump(500);}
            if(_narrator) try{Clipboard.Clear();}catch(ExternalException){}
            SettingsManager.Current=saved;
            File.WriteAllLines(Path.Combine(_directory,"metadata-and-narrator.txt"),_facts.Concat(_speechGaps.Select(x=>"SPEECH GAP: "+x)));
            File.WriteAllLines(Path.Combine(_directory,"all-full-window-pixel-hashes.txt"),_pixels);
        }
    }

    private void Exercise(Window w,string form,string id,string[] transport,bool panel,LocalizationService language,
        MediaSessionService service,MediaSnapshot track,Func<bool> read)
    {
        w.Left=40;w.Top=48;w.ShowActivated=true;w.Show();w.Activate();Pump(260);
        Assert.IsTrue(w.IsVisible&&Foreground(w),"No verified foreground WPF window for "+form);
        var apply=w.GetType().GetMethod("ApplySnapshot",Hidden)!;
        apply.Invoke(w,[track]);Pump(355);apply.Invoke(w,[track]);w.UpdateLayout();Pump(240);
        var t=(CheckBox)w.FindName(id);
        Assert.IsTrue(t.IsVisible&&t.IsEnabled,"Actual glyph is not usable: "+form);
        var peer=UIElementAutomationPeer.CreatePeerForElement(t)??throw new InvalidOperationException("Original WPF peer absent.");
        var toggle=(IToggleProvider)peer.GetPattern(PatternInterface.Toggle)!;
        Assert.AreEqual(AutomationControlType.CheckBox,peer.GetAutomationControlType());
        uint clicks=0, nativeSpaces=0, swallowedSpaces=0;
        foreach(var n in transport)
        {
            var button=w.FindName(n) as ButtonBase??throw new InvalidOperationException("Missing original playback control.");
            button.Click += (_,_)=>clicks++;
        }
        w.AddHandler(UIElement.PreviewKeyDownEvent,new KeyEventHandler((_,e)=>{
            if (e.Key==System.Windows.Input.Key.Space && t.IsKeyboardFocused){nativeSpaces++;if(e.Handled)swallowedSpaces++;}
        }),true);
        _=SetCursorPos(1,1); // The same mouse position on both disposable fixtures; no pointer activation.
        foreach(var loc in (_narrator?Languages.Take(1):Languages))
        {
            language.Apply(loc.Code);Pump(205);
            for(int i=0;i<3&&(!t.IsKeyboardFocused||!Foreground(w));i++){
                if(!Foreground(w)){w.Activate();Pump(190);}
                Keyboard.Focus(t);Pump(285);
            }
            Assert.IsTrue(t.IsKeyboardFocused&&Foreground(w),$"{form}: scoped WPF focus failure (WPF focused={t.IsKeyboardFocused}, foreground={Foreground(w)}, active={w.IsActive}, visible={t.IsVisible}, focusable={t.Focusable}).");
            TestState(true);
            if (loc.Code==InterfaceLanguage.SimplifiedChinese)
            {
                Snapshot(w,form+"-on");
                if(_narrator) Listen(form+" focused Name","name");
            }
            RealSpace();TestState(false);
            if (loc.Code==InterfaceLanguage.SimplifiedChinese)
            {
                Snapshot(w,form+"-off");
                if(_narrator) Listen(form+" native Space to off","off");
            }
            RealSpace();TestState(true);
            if(_narrator&&loc.Code==InterfaceLanguage.SimplifiedChinese) Listen(form+" native Space to on","on");

            void TestState(bool on)
            {
                Assert.AreEqual(on?ToggleState.On:ToggleState.Off,toggle.ToggleState);
                Assert.AreEqual(on,t.IsChecked==true);
                Assert.AreEqual(on,read(),"Confirmed settings no longer drive the glyph.");
                string help = panel ? (on?loc.PanelOn:loc.PanelOff) : (on?loc.CardOn:loc.CardOff);
                // Exact baseline: wide omitted Name; portrait and expanded used the dynamic action tip as Name.
                Assert.AreEqual(_hasNewName?loc.Name:form=="desktop-wide"?"":help,peer.GetName(),form+" expected baseline or stable localized WPF name");
                Assert.AreEqual(help,t.ToolTip as string,"Original contextual tooltip changed.");
                Assert.AreEqual(help,peer.GetHelpText(),"Original helpful action remains distinguishable from the Name.");
                _facts.Add($"{form} / {loc.Code} / {toggle.ToggleState}: Name='{peer.GetName()}'; original HelpText/ToolTip='{help}'.");
            }
            void RealSpace()
            {
                Assert.IsTrue(Foreground(w)&&t.IsKeyboardFocused,"No routed fallback for Space.");
                Chord(0x20);Pump(440);
                Assert.IsTrue(t.IsKeyboardFocused,"Native Space must preserve actual focus.");
            }
        }
        Assert.AreEqual(_narrator?2u:6u,nativeSpaces,$"{form}: required actual native Space transitions did not arrive.");
        Assert.AreEqual(0u,swallowedSpaces,$"{form}: Window handled a lyric key before it reached its control.");
        Assert.AreEqual(0u,clicks,$"{form}: A transport button was inadvertently activated by the lyric toggle.");
        Assert.IsFalse(service.CurrentSnapshot.IsPlaying,$"{form}: Synthetic paused playback must stay paused.");
        _facts.Add($"{form}: {nativeSpaces} real Spaces, no window interception, no transport click, synthetic playback stayed paused.");
    }

    private void Listen(string step,string want)
    {
        Pump(420);
        string result=CopyLast();
        var words=Describe(result,"automatic");
        if(want=="name"&&!words.Contains("歌词"))
        {
            Chord(_narratorKey,0x09);Pump(680);
            result=CopyLast();words=Describe(result,"explicit read current");
        }
        bool good=want switch
        {
            "name"=>words.Contains("歌词"),
            "on"=>Regex.IsMatch(result,@"(?i)(?<!not )(?<!un)\bchecked\b|已选中"),
            _=>Regex.IsMatch(result,@"(?i)\b(?:not checked|unchecked)\b|未选中|没有选中")
        };
        if(!good)_speechGaps.Add(step+" lacked actual Narrator "+want+" evidence.");
        string[] Describe(string raw,string how)
        {
            var tokens=SpokenTokens.Matches(raw).Select(x=>x.Value).Take(18).ToArray();
            int count=tokens.Count(x=>x=="歌词");
            _facts.Add($"{step} real Narrator ({how}): text supplied={raw.Length!=0}; {string.Join(" / ",tokens)}; independent name repetitions={count}.");
            return tokens;
        }
    }
    private string CopyLast()
    {
        var sentinel="MELOS_A11Y_QA_"+Guid.NewGuid().ToString("N");
        try{Clipboard.SetText(sentinel);}catch(ExternalException){return "";}
        var seq=GetClipboardSequenceNumber();Chord(_narratorKey,0x11,0x58);
        for(int i=0;i<15;i++)
        {
            Pump(55);
            if(seq==GetClipboardSequenceNumber())continue;
            try{
                var s=Clipboard.GetText();
                if(s.Length>0&&s.Length<260&&s!=sentinel)return s;
            }catch(ExternalException){}
        }
        return "";
    }
    private void Snapshot(Window w,string name)
    {
        w.UpdateLayout();
        var dpi=VisualTreeHelper.GetDpi(w);
        int width=(int)Math.Ceiling(w.ActualWidth*dpi.DpiScaleX),height=(int)Math.Ceiling(w.ActualHeight*dpi.DpiScaleY);
        var bitmap=new RenderTargetBitmap(width,height,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        bitmap.Render(w);
        int stride=checked(width*4);
        var pixels=new byte[checked(stride*height)];
        bitmap.CopyPixels(pixels,stride,0);
        File.WriteAllBytes(Path.Combine(_directory,name+".sha256bin"),SHA256.HashData(pixels));
        _pixels.Add($"{name} {width}x{height} DPI={dpi.PixelsPerInchX:F0} FULL_RGBA={Convert.ToHexString(SHA256.HashData(pixels))}");
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file=File.Create(Path.Combine(_directory,name+".png"));png.Save(file);
    }
    private static ImageSource Album()
    {
        var v=new DrawingVisual();
        using(var d=v.RenderOpen()){
            d.DrawRectangle(new SolidColorBrush(Color.FromRgb(30,41,54)),null,new Rect(0,0,512,512));
            d.DrawEllipse(new SolidColorBrush(Color.FromRgb(116,110,145)),null,new Point(224,222),130,130);
        }
        var bitmap=new RenderTargetBitmap(512,512,96,96,PixelFormats.Pbgra32);bitmap.Render(v);bitmap.Freeze();return bitmap;
    }
    private static bool Foreground(Window w)=>new WindowInteropHelper(w).Handle is { } handle&&handle!=IntPtr.Zero&&handle==GetForegroundWindow();
    private static bool ReaderActive()
    {
        int id=Process.GetCurrentProcess().SessionId;
        foreach(var p in Process.GetProcessesByName("Narrator"))using(p){if(p.SessionId==id)return true;}
        return false;
    }
    private static void Pump(int ms)
    {
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer(DispatcherPriority.ApplicationIdle){Interval=TimeSpan.FromMilliseconds(ms)};
        timer.Tick+=(_,_)=>{timer.Stop();frame.Continue=false;};timer.Start();Dispatcher.PushFrame(frame);
    }
    private static void Chord(params ushort[] keys)
    {
        var inputs=new Input[keys.Length*2];
        for(int i=0;i<keys.Length;i++)
        {
            var ext=keys[i] is 0x2d or 0x5b?1u:0u;
            inputs[i]=new Input{Type=1,Data=new Union{Key=new KeyInput{VKey=keys[i],Flags=ext}}};
            inputs[inputs.Length-i-1]=new Input{Type=1,Data=new Union{Key=new KeyInput{VKey=keys[i],Flags=ext|2u}}};
        }
        Assert.AreEqual((uint)inputs.Length,SendInput((uint)inputs.Length,inputs,Marshal.SizeOf<Input>()));
    }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern uint SendInput(uint c,Input[] input,int size);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [StructLayout(LayoutKind.Sequential)]private struct Input{public uint Type;public Union Data;}
    [StructLayout(LayoutKind.Explicit)]private struct Union{[FieldOffset(0)]public KeyInput Key;[FieldOffset(0)]public MouseInput Mouse;}
    [StructLayout(LayoutKind.Sequential)]private struct KeyInput{public ushort VKey,Scan;public uint Flags,Time;public UIntPtr Extra;}
    [StructLayout(LayoutKind.Sequential)]private struct MouseInput{public int X,Y;public uint Data,Flags,Time;public UIntPtr Extra;}
}
