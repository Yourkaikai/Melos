using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using AFMediaBar;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Localization;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Services.QQMusic;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Views.Windows;
using Microsoft.Web.WebView2.Wpf;

internal static class Program
{
    private const string Branch = "refs/heads/fix/focus-paused-cue-20261209";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(12);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Primary = "风掠过空旷海岸";
    private const string FirstTranslation = "The wind crosses the empty shore";
    private const string Second = "此刻灯火沿水漂流";
    private const string SecondTranslation = "Now lanterns drift along the water";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 1 || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_REF") != Branch || !Environment.UserInteractive ||
            Process.GetCurrentProcess().SessionId == 0)
            return 64;
        var root=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")!);
        var output=Path.GetFullPath(args[0]);
        if (!output.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase) || Directory.Exists(output))
            return 65;
        Directory.CreateDirectory(output);
        string getIsolatedPath(string name,string prefix)
        {
            var v=Environment.GetEnvironmentVariable(name);
            var absolute=string.IsNullOrWhiteSpace(v)?"":Path.GetFullPath(v);
            if(!absolute.StartsWith(Path.Combine(root,prefix),StringComparison.OrdinalIgnoreCase)||Directory.Exists(absolute))
                throw new ArgumentException("Unexpected already existing or nonisolated fixture profile variable: "+name);
            return absolute;
        }
        var pref=getIsolatedPath("AFMEDIABAR_DATA_DIR","focus-fixture-profile-");
        var webProfile=getIsolatedPath("WEBVIEW2_USER_DATA_FOLDER","focus-fixture-web-");
        Directory.CreateDirectory(pref);
        var originalDefault=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AFMediaBar","FocusWebView2");
        // This fallback is the *exact* stock profile in a newly-created disposable job, never an existing user profile.
        Require(!Directory.Exists(originalDefault),"the disposable runner already had an original Focus browser profile");
        Require(Environment.GetEnvironmentVariable("MELOS_FOCUS_ENTRY_COMPARE") is null,"stock Focus entry only");

        var app=new App();
        app.InitializeComponent();
        var hook=typeof(App).GetMethod("OnStartup",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.DeclaredOnly);
        Require(hook is not null,"Expected only the original app resource initializer: no tray/startup workers");
        app.Startup-=hook!.CreateDelegate<StartupEventHandler>(app);
        app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
        app.Startup+=async (_,_) =>
        {
            int result=1;
            try { result=await Capture(app,output,webProfile,originalDefault); }
            catch(Exception e) { Console.Error.WriteLine(e); }
            finally { FocusLyricsWindow.CloseCurrent(); app.Shutdown(result); }
        };
        return app.Run();
    }

    private static async Task<int> Capture(App app,string output,string webProfile,string originalDefault)
    {
        using var localize=new LocalizationService();
        localize.Apply(InterfaceLanguage.SimplifiedChinese);
        SettingsManager.Current=new AppSettings();
        SettingsManager.SetFullPanelPresentationSettings(SettingsManager.Current.FullPanelPresentation with { FocusBilingualEnabled=true });
        var prefs=DesktopCardSettings.Default with { Style=DesktopCardStyle.FlagshipWidescreen,
            LyricsVisible=true, IsOpen=true, Left=42, Top=44, Topmost=false };
        SettingsManager.SetDesktopCardSettings(prefs);
        var catalog=new MediaSessionCatalog();
        catalog.Dispose(); // no real system media sessions; constructor's reconnect becomes a no-op.
        var source=new FixtureProvider();
        var resolver=new MediaSourceProcessResolver();
        using var media=new MediaSessionService(catalog,new MediaSessionSelectionService(catalog),
            new MediaSnapshotBuilder(new LyricsService()),[source],new MediaSourceActivationService(resolver));
        using var icon=new AppIconService();
        using var appearance=new WindowAppearanceService(new NativeWindowBackdropAdapter(),icon);
        using var monitor=new AudioMonitorService();
        using var favorites=new QQMusicFavoriteService(media);
        var audioProcess=new AudioProcessInfoService();
        var audio=new AudioInteractionService(new AudioDeviceService(),
            new ApplicationVolumeService(resolver,new ApplicationIconService(audioProcess),audioProcess),media,monitor);
        var card=new DesktopMusicCardWindow(media,audio,appearance,favorites);
        card.ApplyDesktopCardSettings(prefs,reposition:false);
        card.Left=42;card.Top=44;card.ShowActivated=true;
        var painted=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        card.ContentRendered+=(_,_)=>painted.TrySetResult();
        card.Show();card.Activate();
        try
        {
            await painted.Task.WaitAsync(Timeout);
            await Until(() => Task.FromResult(media.CurrentSnapshot?.Title == FixtureProvider.Title),"deterministic media provider connected");
            // On real system motion the retail card animates its first appearance. Hit-test after that
            // has settled instead of equating an early Windows message to a routed control click.
            await Task.Delay(1100);
            card.Activate();
            card.UpdateLayout();
            var control=new[]{"WideFocusButton","FocusModeButton","SquareFocusButton","BarFocusButton"}
                .Select(n=>card.FindName(n) as ButtonBase).FirstOrDefault(b=>b is {IsVisible:true,IsEnabled:true,ActualWidth:>0});
            var cardHwnd=new WindowInteropHelper(card).Handle;
            if(control is null)
            {
                var more=card.FindName("WideStyleButton") as ButtonBase;
                Require(more is not null && await Desktop.Click(cardHwnd,more),"real visible original card More input failed");
                await Until(()=>Task.FromResult(card.FindName("PopFocusLaunchButton") is ButtonBase { IsVisible:true }),
                    "real original More → Focus action");
                control=(ButtonBase)card.FindName("PopFocusLaunchButton");
            }
            var clicked=control.Name;
            int routed=0;
            control.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler((_,_)=>routed++), true);
            Require(await Desktop.Click(cardHwnd,control),"real Windows pointer did not own and hit exact Focus action");
            for(int i=0;routed==0 && i<24;i++) await Task.Delay(50);
            if(routed==0 && !FocusFlightTransitionWindow.IsFlightActive && !FocusLyricsWindow.IsOpen)
            {
                card.Activate();
                Require(await Desktop.Click(cardHwnd,control),"same exact Focus action could not receive second attempt");
                for(int i=0;routed==0 && i<24;i++) await Task.Delay(50);
            }
            Require(routed==1,"expected exactly one original WPF Focus button click readback");
            Console.WriteLine($"FOCUS_ENTRY native_pointer={clicked}; actualWpfRoutedClick={routed}");
            bool sawFlight=FocusFlightTransitionWindow.IsFlightActive;
            try {
                await Until(()=>{sawFlight|=FocusFlightTransitionWindow.IsFlightActive;
                    return Task.FromResult(app.Windows.OfType<FocusLyricsWindow>().Any(w=>w.IsVisible) &&
                        !FocusFlightTransitionWindow.IsFlightActive);},
                    "real clicked card did not reveal original Focus after flight");
            } catch(TimeoutException) {
                Console.Error.WriteLine("FOCUS_AFTER_ROUTE "+JsonSerializer.Serialize(new {
                    sawFlight, FocusFlightTransitionWindow.IsFlightActive, FocusLyricsWindow.IsOpen,
                    windows=app.Windows.OfType<Window>().Select(w=>new{type=w.GetType().Name,w.IsVisible,w.IsActive}).ToArray()
                },Json));
                throw;
            }
            var focus=app.Windows.OfType<FocusLyricsWindow>().Single(w=>w.IsVisible);
            await Until(async ()=>focus.Content is WebView2 { CoreWebView2:not null } v &&
                await Bool(v,"location.pathname==='/focus.html' && document.visibilityState==='visible' && !!document.querySelector('.stage-tile[data-stage-id=\"gold\"]')"),"real Focus local page");
            var view=(WebView2)focus.Content;
            var actualProfile=Path.GetFullPath(view.CoreWebView2.Environment.UserDataFolder);
            bool UnderNew(string root)
            {
                var rel=Path.GetRelativePath(root,actualProfile);
                return rel=="." || rel.Equals("EBWebView",StringComparison.OrdinalIgnoreCase);
            }
            bool explicitProfile=UnderNew(webProfile), originalFresh=UnderNew(originalDefault);
            bool preassignedNowExists=Directory.Exists(webProfile), defaultNowExists=Directory.Exists(originalDefault);
            Console.WriteLine($"V2_PROFILE explicitReported={explicitProfile}; originalFreshReported={originalFresh}; " +
                    $"privateOverrideOnDisk={preassignedNowExists}; privateOriginalOnDisk={defaultNowExists}; " +
                    $"browserPid={view.CoreWebView2.BrowserProcessId}; webRuntime={view.CoreWebView2.Environment.BrowserVersionString}");
            Require((explicitProfile||originalFresh) && (preassignedNowExists!=defaultNowExists),
                "no unique fresh WebView2 profile; not an isolated browser process group");
            var focusHwnd=new WindowInteropHelper(focus).Handle;
            var rect=Desktop.Geometry(focusHwnd);
            var browser=await Eval(view,"[innerWidth,innerHeight,devicePixelRatio,document.querySelector('#lyric-canvas').width,document.querySelector('#lyric-canvas').height]");
            var dim=browser.EnumerateArray().Select(v=>v.GetDouble()).ToArray();
            Require(dim.Length==5 && dim.All(d=>d>0) && Math.Abs(dim[0]*dim[2]-rect.Width)<=2 && Math.Abs(dim[1]*dim[2]-rect.Height)<=2 &&
                Math.Abs(dim[2]*96-rect.Dpi)<=1,"browser viewport/DPR did not match exact owned native client crop");
            Require(await Bool(view,"!matchMedia('(prefers-reduced-motion: reduce)').matches"),
                "exact bug needs the real motion-enabled rendering path");
            Require(await Bool(view,"(() => { const v=document.querySelector('.stage-tile[data-stage-id=\"gold\"]'); v.click(); return v.getAttribute('aria-pressed')==='true'; })()"),
                "original Gold stage not selected");
            source.Set(true,2.2);
            await See(view,Primary,FirstTranslation,true);
            await Task.Delay(650);
            await OriginalKey(view,focus,focusHwnd,0x20);
            await Until(()=>Task.FromResult(source.PauseCount==1 && !source.Current.IsPlaying),"actual Space paused the source");
            await See(view,Primary,FirstTranslation,false);
            var midline=await Ink(view);
            Require(midline.GetProperty("visibleInk").GetInt32()>0,"normal mid-line pause lost the primary lyric");
            await OriginalKey(view,focus,focusHwnd,0x27);
            await Until(()=>Task.FromResult(source.Seeks.Count==1 && Math.Abs(source.Current.Position-12)<.00001),
                "actual right arrow sought to exact next-line boundary");
            await Until(async()=>{
                var s=await State(view);
                return s.GetProperty("visible").GetBoolean() && s.GetProperty("translationVisible").GetBoolean() &&
                    s.GetProperty("translation").GetString()==SecondTranslation &&
                    s.GetProperty("live").GetString()?.Contains(Second,StringComparison.Ordinal)==true &&
                    s.GetProperty("playLabel").GetString()=="播放";},
                "new original paused cue and translated line both have correct DOM state");
            await Task.Delay(550);
            Require(!source.Current.IsPlaying && source.Current.Position==12,"fixture accidentally advanced paused media time");
            var readback1=await Ink(view);
            var screenshot=Desktop.Capture(focusHwnd,rect);
            Desktop.WriteBmp(Path.Combine(output,"paused-seek.bmp"),rect.Width,rect.Height,screenshot);
            await Task.Delay(350);
            var readback2=await Ink(view);
            Require(!source.Current.IsPlaying && source.Current.Position==12,"second read not on frozen exact cue");
            await OriginalKey(view,focus,focusHwnd,0x20);
            await Until(()=>Task.FromResult(source.PlayCount==1 && source.Current.IsPlaying),"actual Space resumed source");
            await See(view,Second,SecondTranslation,true);
            var resumed=await Ink(view);
            Require(resumed.GetProperty("visibleInk").GetInt32()>0,"normal original entrance did not play after resume");
            Desktop.WriteBmp(Path.Combine(output,"after-resume.bmp"),rect.Width,rect.Height,Desktop.Capture(focusHwnd,rect));
            await OriginalKey(view,focus,focusHwnd,0x1b);
            await Until(()=>Task.FromResult(!FocusLyricsWindow.IsOpen && card.IsVisible),"actual Escape closed Focus and kept card");
            var readable=readback1.GetProperty("visibleInk").GetInt32()>=80 && readback2.GetProperty("visibleInk").GetInt32()>=80;
            var red=readback1.GetProperty("maxAlpha").GetInt32()==0 && readback2.GetProperty("maxAlpha").GetInt32()==0;
            var report=new{routedFocusClicks=routed, sawFlight, geometry=rect,
                soughtWhilePausedTo=12, exactPausedTimeStayed=true, visibleTranslation=SecondTranslation, midline, readback1,readback2,resumed,
                readable, reproducedBlank=red, resumeCommands=source.PlayCount, close=true};
            File.WriteAllText(Path.Combine(output,"paused-cue-result.json"),JsonSerializer.Serialize(report,Json));
            Console.WriteLine("FOCUS_PAUSED_CUE "+JsonSerializer.Serialize(report,Json));
            return readable ? 0 : red ? 3 : 4; // 3 uniquely denotes verified original visual fault; 4 is inconclusive.
        }
        finally { FocusLyricsWindow.CloseCurrent(); card.Close(); }
    }

    private static Task<JsonElement> Ink(WebView2 view) => Eval(view,"""
        (()=>{const c=document.querySelector('#lyric-canvas'),x=c.getContext('2d');
              const pixels=x.getImageData(0,0,c.width,c.height).data;
              let maxAlpha=0,visibleInk=0; for(let i=3;i<pixels.length;i+=4) {
                maxAlpha=Math.max(maxAlpha,pixels[i]); if (pixels[i]>20) visibleInk++; }
              return {maxAlpha,visibleInk,width:c.width,height:c.height};})()
        """);

    private static async Task See(WebView2 view,string line,string translation,bool playing)
    {
        JsonElement latest=default;
        try {
            await Until(async()=> {
                var data=latest=await State(view);
                return data.GetProperty("visible").GetBoolean() && data.GetProperty("ink").GetBoolean() &&
                    data.GetProperty("live").GetString()?.Contains(line,StringComparison.Ordinal)==true &&
                    data.GetProperty("translation").GetString()==translation && data.GetProperty("translationVisible").GetBoolean() &&
                    data.GetProperty("playLabel").GetString()==(playing?"暂停播放":"播放");
            },"original readable lyric + visible bilingual + matching transport: "+line);
        } catch(TimeoutException) {
            if(latest.ValueKind!=JsonValueKind.Undefined)Console.Error.WriteLine("V2_LAST_READBACK "+latest.GetRawText());
            throw;
        }
    }

    private static Task<JsonElement> State(WebView2 view) => Eval(view,"""
        (()=>{const lyric=document.querySelector('#lyric-canvas'), current=document.querySelector('#focus-bilingual'),
              trans=document.querySelector('#focus-bilingual-text'),
              c=document.createElement('canvas');c.width=128;c.height=96;
              const x=c.getContext('2d');x.drawImage(lyric,0,0,128,96);
              const data=x.getImageData(0,0,128,96).data;
              let count=0;for(let i=3;i<data.length;i+=4) if(data[i]>20) count++;
              const b=trans.getBoundingClientRect(), alpha=Number(getComputedStyle(trans).opacity);
              const translationVisible=!current.hidden&&trans.checkVisibility({opacityProperty:true,visibilityProperty:true})&&
                  alpha>=0.6&&b.width>10&&b.height>8&&b.left>=0&&b.right<=innerWidth+1&&b.top>=0&&b.bottom<=innerHeight+1;
              return {visible:document.visibilityState==='visible'&&lyric.checkVisibility()&&
                    document.querySelector('.stage-tile[data-stage-id="gold"]').getAttribute('aria-pressed')==='true',
                ink:count>3, live:document.querySelector('#lyric').textContent.trim(),
                translation:trans.textContent.trim(),translationVisible,translationOpacity:alpha,translationBounds:[b.left,b.top,b.width,b.height],
                translationHidden:current.hidden, playLabel:document.querySelector('#pause-btn').getAttribute('aria-label'),
                tier:document.body.dataset.perfTier, performanceNow:performance.now()};})()
        """);
    private static async Task OriginalKey(WebView2 view,Window window,nint root,byte key)
    {
        window.Activate();
        view.Focus();
        Require(await Bool(view,"(() => {const e=document.querySelector('#stage-viewport');e.focus({preventScroll:true});return document.activeElement===e;})()"),
            "original stage keyboard target absent");
        Require(Desktop.Key(root,key),"owned original Focus is not the foreground keyboard target");
    }
    private static async Task<JsonElement> Eval(WebView2 view,string js) => 
        JsonSerializer.Deserialize<JsonElement>(await view.ExecuteScriptAsync(js).WaitAsync(Timeout));
    private static async Task<bool> Bool(WebView2 view,string js) =>
        await view.ExecuteScriptAsync(js).WaitAsync(Timeout)=="true";
    internal static void Require(bool yes,string message){if(!yes)throw new InvalidOperationException(message);}
    private static async Task Until(Func<Task<bool>> f,string why)
    {
        var s=Stopwatch.StartNew();
        do{if(await f())return;await Task.Delay(40);}while(s.Elapsed<Timeout);
        throw new TimeoutException(why);
    }

    private sealed class FixtureProvider : IControllableMediaSourceProvider
    {
        public const string Title="Focus paused cue fixture";
        public string ProviderKey=>"provider:FocusPausedCue";
        public string PrimarySourceId=>"FocusPausedCueFixture.exe";
        public int PauseCount, PlayCount;
        public List<double> Seeks {get;}=[];
        private readonly LyricsResult _data=new("synthetic offline only",new LyricDocument(
          [new LyricLine(0,12,Primary){Translation=FirstTranslation, Words=[new(0,3,"风掠过"),new(3,7,"空旷"),new(7,12,"海岸")]},
           new LyricLine(12,25,Second){Translation=SecondTranslation, Words=[new(12,15,"此刻"),new(15,19,"灯火"),new(19,25,"沿水漂流")]},
           new LyricLine(25,42,"无声的月落向山后"){Translation="A quiet moon sinks beyond the ridge"}],
          LyricsSyncType.MixedSynced,"QA only"));
        public MediaSnapshot Current {get; private set;}=MediaSnapshot.Disconnected;
        public event Action<IMediaSourceProvider,MediaSnapshot?>? SnapshotChanged;
        public bool CanHandle(string sourceId)=>sourceId==PrimarySourceId;
        public void UpdateSessionSnapshot(MediaSnapshot snapshot) {}
        public void Start()=>Set(false,2.2);
        public void Set(bool playing,double position)
        {
            Current=MediaSnapshot.Disconnected with { IsConnected=true, IsPlaying=playing, CanPlayPause=true, CanSeek=true,
                Position=position, Duration=42, PlaybackRate=1, TimelineUpdatedAt=DateTimeOffset.UtcNow, Title=Title,
                Artist="Offline synthetic fixture", SourceId=PrimarySourceId, SourceName="Focus fixture", Lyrics=_data };
            SnapshotChanged?.Invoke(this,Current);
        }
        public Task<bool> TryExecuteCommandAsync(MediaTransportCommand command,CancellationToken cancellationToken=default)
        {
            if(command is not (MediaTransportCommand.Play or MediaTransportCommand.Pause)) return Task.FromResult(false);
            bool resume=command==MediaTransportCommand.Play;
            if(resume)PlayCount++; else PauseCount++;
            var pos=Current.Position+(Current.IsPlaying?(DateTimeOffset.UtcNow-Current.TimelineUpdatedAt).TotalSeconds:0);
            Set(resume,Math.Clamp(pos,0,42));
            return Task.FromResult(true);
        }
        public Task<bool> TrySeekAsync(MediaSnapshot snapshot,double positionSeconds,Func<bool>? stillSelected=null,
            CancellationToken cancellationToken=default)
        {
            if(stillSelected?.Invoke()==false||snapshot.Title!=Title||positionSeconds<0||positionSeconds>42) return Task.FromResult(false);
            Seeks.Add(positionSeconds);
            Set(Current.IsPlaying,positionSeconds);
            return Task.FromResult(true);
        }
        public void Dispose(){}
    }
}