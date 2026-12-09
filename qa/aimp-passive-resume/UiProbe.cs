using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Components;
using AFMediaBar.Views.Windows;
using Microsoft.Extensions.DependencyInjection;

static partial class PassiveAimpProbe
{
    const BindingFlags Members=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
    const string BeforeLyric="Fixture before resume";
    const string AfterLyric="Fixture after resume";
    record Surface(string Name,Window Host,ButtonBase Button,HiFiTransportIcon Icon,TaskbarFullPanelWindow? Panel=null);
    record UiSample(long Ms,Raw Native,Layer? Provider,Layer? Published,bool GlyphPlaying,string? ButtonName,
        string? LyricPresenter,string? VisibleLyric,double? Progress);
    record Outcome(bool Valid,bool Passed);

    static int StartUi(string[] args)
    {
        try
        {
            BindOwnedPlayer(args);
            var app=new AFMediaBar.App{ShutdownMode=ShutdownMode.OnExplicitShutdown};
            app.InitializeComponent();
            app.Startup+=(_,_)=>app.Dispatcher.BeginInvoke(new Action(async()=>{
                try { app.Shutdown(await RunUi(app)); }
                catch(Exception e){Log(new{stage="ui-invalid",error=e.ToString()});app.Shutdown(3);}
            }),DispatcherPriority.ApplicationIdle);
            return app.Run();
        }
        catch(Exception e){Log(new{stage="ui-invalid",error=e.ToString()});return 3;}
    }

    static async Task<T> FindUi<T>(Func<T?> read,int limit,string phase) where T:class
    {
        var sw=Stopwatch.StartNew();
        do
        {
            if(read() is T value)return value;
            await Task.Delay(30);
        }while(sw.ElapsedMilliseconds<limit);
        throw new InvalidOperationException(phase);
    }

    static object? ReadField(object o,string name)=>(o.GetType().GetField(name,Members)
        ??throw new InvalidOperationException("Missing fixture field: "+name)).GetValue(o);
    static T Named<T>(FrameworkElement control,string name) where T:class =>
        control.FindName(name) as T ?? throw new InvalidOperationException("Missing production element: "+name);
    static string? ReadPanelLyric(TaskbarFullPanelWindow p)=>ReadField(p,"_lastPanelLyric") as string;

    static void SetOnlySyntheticLyrics(AimpMediaProvider provider)
    {
        var key=ReadField(provider,"_currentTrackKey") as string;
        Check(key?.Contains(Title,StringComparison.OrdinalIgnoreCase)==true,"actual AIMP fixture key");
        var cache=ReadField(provider,"_lyricsCache")??throw new InvalidOperationException("missing native lyric cache");
        var set=cache.GetType().GetMethod("Set",Members)??throw new InvalidOperationException("missing cache setter");
        set.Invoke(cache,[key,new LyricsResult("QA local synthetic text",new LyricDocument(
            [new(0,7.15,BeforeLyric),new(7.15,110,AfterLyric)],LyricsSyncType.LineSynced,"QA"))]);
    }

    static UiSample Sample(Stopwatch watch,MediaSessionService service,Surface surface)
    {
        var p=surface.Panel;
        return new(watch.ElapsedMilliseconds,Player(),Shape(providerSnapshot),Shape(service.CurrentSnapshot),
            surface.Icon.IsPlaying,AutomationProperties.GetName(surface.Button),
            p is null?null:ReadPanelLyric(p),
            p is null?null:Named<TextBlock>(p,"PanelCurrentLyric").Text,
            p is null?null:Named<Slider>(p,"ProgressSlider").Value);
    }

    static async Task<Outcome> TryUi(MediaSessionService service,Surface surface,string trial,int attempt)
    {
        // No seek or synthetic playback snapshot: start from zero and advance the real AIMP clock.
        Query(Command,Stop);
        await Await(p=>p.State!=Playing,2500,"pre-trial stop");
        Query(Command,Play);
        await Await(p=>Same(p.Path,fixture)&&p.State==Playing&&p.Ms<=900&&p.LengthMs>100000,3200,"natural from-zero start");
        await Await(p=>Same(p.Path,fixture)&&p.State==Playing&&p.Ms>=5800&&p.Ms<=6450,8200,"cursor reached six seconds");
        var ready=await FindUi(()=>IsFixture(service.CurrentSnapshot)&&surface.Icon.IsPlaying&&surface.Host.IsVisible&&
            surface.Button.IsVisible&&surface.Button.IsEnabled&&
            (surface.Panel is null||ReadPanelLyric(surface.Panel)==BeforeLyric)?surface:null,1700,
            "live production surface did not show playing and its pre-resume lyrics");
        var before=DateTimeOffset.UtcNow;
        ready.Button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var paused=await Await(p=>Same(p.Path,fixture)&&p.State==Paused&&p.Ms>=5700&&p.Ms<=7450,2400,
            "actual AIMP pause after production button click");
        UiSample? heldStart=null,heldEnd=null;
        if(trial=="awaken-after-observed-pause")
        {
            await FindUi(()=>IsFixture(providerSnapshot)&&providerSnapshot is {IsPlaying:false}&&
                IsFixture(service.CurrentSnapshot)&&service.CurrentSnapshot is{IsPlaying:false}&&!surface.Icon.IsPlaying?
                surface:null,2400,"sustained real pause was not visible");
            var heldClock=Stopwatch.StartNew();
            heldStart=Sample(heldClock,service,surface);
            await Task.Delay(480);
            heldEnd=Sample(heldClock,service,surface);
        }
        Check(Player().State==Paused&&Same(CurrentFile(),fixture),"recheck on the same paused track before restoring playback");
        bool providerSawPause=IsFixture(providerSnapshot)&&providerSnapshot is{IsPlaying:false} ps&&ps.TimelineUpdatedAt>=before;
        var issued=DateTimeOffset.UtcNow;
        var watch=Stopwatch.StartNew();
        if(trial=="double-click")
            surface.Button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        else
            Query(Command,PlayPause);
        var readings=new List<UiSample>();
        do
        {
            readings.Add(Sample(watch,service,surface));
            if(watch.ElapsedMilliseconds>=2650)break;
            await Task.Delay(50);
        }while(true);
        var last=readings[^1];
        var firstNative=readings.Find(x=>Same(x.Native.Path,fixture)&&x.Native is {State:Playing}&&x.Native.Ms>paused.Ms-250);
        var nativeRestored=firstNative is not null&&last.Native is{State:Playing}&&last.Native.Ms>=paused.Ms+1250;
        var firstPublished=readings.Find(x=>x.Published is {Id:"AIMP.exe",Playing:true} m&&m.Clock>=issued&&
             m.Title.Contains(Title,StringComparison.OrdinalIgnoreCase));
        var firstGlyph=readings.Find(x=>firstPublished is not null&&x.Ms>=firstPublished.Ms&&x.GlyphPlaying);
        var firstLyric=readings.Find(x=>x.LyricPresenter==AfterLyric);
        var slow=trial=="awaken-after-observed-pause";
        var authoritativePause=providerSawPause||readings.Exists(x=>x.Provider is{Playing:false} l&&l.Clock>=before);
        // A bad second click can keep AIMP paused and subsequently generate a genuine pause.
        // Count it as a valid failure if no provider pause had arrived before that second click.
        bool pathProven = slow ? authoritativePause : trial=="double-click" ? !providerSawPause : !authoritativePause;
        var valid=pathProven && (trial=="double-click" || nativeRestored && firstPublished is not null);
        var steadyPaused=heldStart is null || heldEnd is not null&&
            heldStart.Native.State==Paused&&heldEnd.Native.State==Paused&&!heldStart.GlyphPlaying&&!heldEnd.GlyphPlaying&&
            Math.Abs(heldStart.Native.Ms-heldEnd.Native.Ms)<80&&
            (surface.Panel is null || heldStart.LyricPresenter==BeforeLyric&&heldEnd.LyricPresenter==BeforeLyric&&
             Math.Abs(heldStart.Progress!.Value-heldEnd.Progress!.Value)<0.12);
        var lyricsFollow=surface.Panel is null ||
            firstLyric is not null&&last.LyricPresenter==AfterLyric;
        var passed=valid&&nativeRestored&&firstPublished is not null&&
            last.GlyphPlaying&&firstGlyph is not null&&firstGlyph.Ms-firstPublished.Ms<=450&&lyricsFollow&&steadyPaused;
        Log(new {stage="ui-surface",surface=surface.Name,trial,attempt,valid,passed,
            pausedMs=paused.Ms,authoritativePause,nativeRestored,firstNative=firstNative?.Ms,firstPublished=firstPublished?.Ms,
            firstGlyph=firstGlyph?.Ms,firstLyric=firstLyric?.Ms,steadyPaused,
            heldStart,heldEnd,first=readings[0],last,
            timeline=readings.Select(x=>new{x.Ms,raw=x.Native.State,position=x.Native.Ms,
                p=x.Published?.Playing,g=x.GlyphPlaying,l=x.LyricPresenter})});
        return new(valid,passed);
    }

    static async Task<int> RunUi(AFMediaBar.App app)
    {
        var service=AFMediaBar.App.Services.GetRequiredService<MediaSessionService>();
        var aimp=AFMediaBar.App.Services.GetRequiredService<AimpMediaProvider>();
        aimp.SnapshotChanged+=(_,s)=>providerSnapshot=s;
        var capsuleHost=await FindUi(()=>app.Windows.OfType<TaskbarWindow>().FirstOrDefault(x=>x.IsVisible&&
            x.FindName("MediaControl") is TaskBarMediaControl),15000,"normal Explorer-mounted production capsule was not visible");
        var capsule=Named<TaskBarMediaControl>(capsuleHost,"MediaControl");
        SettingsManager.SetLyricsEnabled(true);
        SettingsManager.SetFullPanelPresentationSettings(SettingsManager.Current.FullPanelPresentation with{LyricsVisible=true});
        await FindUi(()=>IsFixture(service.CurrentSnapshot)?service.CurrentSnapshot:null,8500,"production source did not detect AIMP fixture");
        SetOnlySyntheticLyrics(aimp);
        await FindUi(()=>service.CurrentSnapshot?.Lyrics?.Source=="QA local synthetic text"?service.CurrentSnapshot:null,
            4100,"actual provider did not publish the synthetic lyric cache; timing assertion not exercised");
        var taskBar=await FindUi(()=>{
            foreach(var (name,morph) in new[]{("TaskbarRestPlayPauseButton","TaskbarRestPlayPauseMorph"),
                    ("TaskbarPlayPauseButton","TaskbarPlayPauseMorph")})
                if(capsule.FindName(name) is ButtonBase {IsVisible:true,IsEnabled:true} button)
                    return new Surface("capsule:"+name,capsuleHost,button,Named<HiFiTransportIcon>(capsule,morph));
            return null;
        },4000,"production taskbar had no visible play button with the default fixture layout");
        async Task<Surface> OpenOrGetFullPanel()
        {
            var open=app.Windows.OfType<TaskbarFullPanelWindow>().FirstOrDefault(x=>x.IsVisible);
            if(open is null)
            {
                capsule.RequestOpenFullPanel();
                open=await FindUi(()=>app.Windows.OfType<TaskbarFullPanelWindow>().FirstOrDefault(x=>x.IsVisible),
                    5200,"normal capsule route did not open a fresh production full panel");
            }
            return new Surface("full panel",open,Named<ButtonBase>(open,"PlayButton"),
                Named<HiFiTransportIcon>(open,"PanelPlayPauseMorph"),open);
        }
        Log(new{stage="ui-start",title=service.CurrentSnapshot?.Title,capsule=taskBar.Name,
            lyricFixture=service.CurrentSnapshot?.Lyrics?.Source,assembly=typeof(TaskBarMediaControl).Assembly.GetName().Version?.ToString(),
            mode="production App, mounted TaskbarWindow, actual WPF routed Button Click, actual AIMP, independent native state; only lyrics are synthetic"});
        var all=new List<bool>();
        // All capsule gestures precede the full panel. A normal capsule gesture can dismiss that popup;
        // never keep holding a closed panel or confuse popup replacement with a playback regression.
        var work = new Func<Task<Surface>>[]{()=>Task.FromResult(taskBar),OpenOrGetFullPanel};
        foreach(var getSurface in work)
        foreach(var kind in new[]{"native-quick-resume","awaken-after-observed-pause","double-click"})
        {
            bool valid=false;
            string? which=null;
            for(int attempt=1;attempt<=3&&!valid;attempt++)
            {
                var surface=await getSurface();
                which=surface.Name;
                Outcome result;
                try { result=await TryUi(service,surface,kind,attempt); }
                finally
                {
                    // Observe each panel scenario in a newly opened instance, so a genuine persistent
                    // stale clock in one scenario cannot block the positive control in the next.
                    if(surface.Panel is { IsVisible:true } instance) instance.Close();
                }
                if(!result.Valid)continue;
                valid=true;
                all.Add(result.Passed);
            }
            Check(valid,"No valid fixture "+which+" "+kind+"; do not count skipped race as a pass");
        }
        Log(new{stage="ui-result",tested=all.Count,passed=all.Count(x=>x),pass=all.All(x=>x)});
        return all.All(x=>x)?0:4;
    }
}
