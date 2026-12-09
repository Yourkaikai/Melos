using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Windows.Media.Control;

static partial class PlayerProbe
{
    const string TrackA = "MelosQA-Tone-Alpha", TrackB = "MelosQA-Tone-Beta";
    static string Key = "";
    static bool Belongs(string? id) => id is not null && (Key switch
    {
        "aimp" => id.Contains("aimp",StringComparison.OrdinalIgnoreCase),
        "foobar" => id.Contains("foobar",StringComparison.OrdinalIgnoreCase),
        "vlc" => id.Contains("vlc",StringComparison.OrdinalIgnoreCase) || id.Contains("VideoLAN",StringComparison.OrdinalIgnoreCase),
        "edge" => id.Contains("edge",StringComparison.OrdinalIgnoreCase),
        "apple" => id.Contains("AppleMusic",StringComparison.OrdinalIgnoreCase),
        "brave" => id.Contains("brave",StringComparison.OrdinalIgnoreCase),
        "chrome" => id.Contains("chrome",StringComparison.OrdinalIgnoreCase),
        "musicplayer2" => MusicPlayer2ClientControls.IsMusicPlayer2Source(id),
        _ => false
    });
    static bool Matches(string? title,string expected=TrackA) => title?.Contains(expected,StringComparison.OrdinalIgnoreCase)==true;
    static void Log(object o) => Console.WriteLine(JsonSerializer.Serialize(o));
    record Native(string Id,string Title,string Artist,string Playback,double Position,double Length,bool CanPlay,bool CanPause,bool CanNext,bool CanSeek);
    record Engine(string Id,string Source,string Title,bool Playing,double Position,double Duration,bool CanPlayPause,bool CanNext,bool CanSeek);
    static Engine? Read(MediaSessionService s) =>
        s.CurrentSnapshot is { IsConnected:true } p
        ? new(p.SourceId,p.SourceName,p.Title,p.IsPlaying,p.Position,p.Duration,p.CanPlayPause,p.CanSkipNext,p.CanSeek) : null;
    static async Task<Native?> ReadNative(GlobalSystemMediaTransportControlsSessionManager? m)
    {
        if(m is null) return null;
        foreach(var session in m.GetSessions())
        {
            try
            {
                string id=session.SourceAppUserModelId ?? "";
                if (!Belongs(id)) continue;
                var x=await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
                if (!(Matches(x?.Title) || Matches(x?.Title,TrackB))) continue;
                var info=session.GetPlaybackInfo();
                var timeline=session.GetTimelineProperties();
                return new(id,x!.Title,x.Artist,info.PlaybackStatus.ToString(),
                    (timeline.Position-timeline.StartTime).TotalSeconds,
                    (timeline.EndTime-timeline.StartTime).TotalSeconds,
                    info.Controls.IsPlayEnabled,info.Controls.IsPauseEnabled,info.Controls.IsNextEnabled,info.Controls.IsPlaybackPositionEnabled);
            }
            catch(Exception e) { Log(new { stage="native-read-error", type=e.GetType().Name, hresult=e.HResult }); }
        }
        return null;
    }
    static async Task<Engine?> WaitEngine(MediaSessionService service,Func<Engine,bool> predicate,int seconds)
    {
        var watch=Stopwatch.StartNew();
        while(watch.Elapsed.TotalSeconds<seconds)
        {
            var engine=Read(service);
            if(engine is not null && Belongs(engine.Id) && predicate(engine)) return engine;
            await Task.Delay(200);
        }
        return null;
    }
    static async Task Run()
    {
        var lyrics=new LyricsService();
        SettingsManager.SetLyricsEnabled(false);
        var catalog=new MediaSessionCatalog();
        var resolver=new MediaSourceProcessResolver();
        var selection=new MediaSessionSelectionService(catalog,processResolver:resolver);
        IMediaSourceProvider[] providers=Key=="aimp" ? [new AimpMediaProvider(lyrics)] : [];
        var render=new MediaSnapshotBuilder(lyrics);
        using var service=new MediaSessionService(catalog,selection,render,providers,new MediaSourceActivationService(resolver));
        GlobalSystemMediaTransportControlsSessionManager? native=null;
        try { native=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(7)); }
        catch(Exception e) { Log(new { stage="native-unavailable", type=e.GetType().Name, hresult=e.HResult }); }
        var assembly=typeof(MediaSessionService).Assembly;
        Log(new { stage="probe-start", player=Key, adapterVersion=assembly.GetName().Version, session=Process.GetCurrentProcess().SessionId,
            architecture=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            nativeManager=native is not null, scope="production source at pinned V1.4.2, no WPF application UI" });
        var begun=Stopwatch.StartNew();
        Native? firstNative=null,lastNative=null;
        Engine? firstEngine=null,lastEngine=null,otherEngine=null;
        while(begun.Elapsed.TotalSeconds<20)
        {
            var fromWindows=await ReadNative(native);
            var fromMelos=Read(service);
            if(fromWindows is not null && Matches(fromWindows.Title)) { firstNative??=fromWindows; lastNative=fromWindows; }
            if(fromMelos is not null && Belongs(fromMelos.Id) && Matches(fromMelos.Title)) { firstEngine??=fromMelos; lastEngine=fromMelos; }
            else if(fromMelos is not null) otherEngine=fromMelos;
            if(begun.Elapsed.TotalSeconds>=5 && lastEngine is { Playing:true } &&
                (native is null || lastNative is { Playback:"Playing" } || Key=="aimp")) break;
            await Task.Delay(450);
        }
        bool elapsedNative=firstNative is not null && lastNative!.Position-firstNative.Position>=0.5;
        bool elapsedEngine=firstEngine is not null && lastEngine!.Position-firstEngine.Position>=0.5;
        Log(new { stage="initial-observation", player=Key, firstNative,lastNative,firstEngine,lastEngine,otherEngine,elapsedNative,elapsedEngine });
        bool pauseAck=false,resumeAck=false,pauseObserved=false,resumeObserved=false,seekObserved=false;
        bool resumeKeptPosition=false,seekKeptPlaying=false;
        Engine? paused=null,resumed=null,sought=null,next=null,previous=null;
        if(Key!="musicplayer2" && lastEngine is { CanPlayPause:true,Playing:true })
        {
            try
            {
                pauseAck=await service.SetPlaybackAsync(false).WaitAsync(TimeSpan.FromSeconds(6));
                paused=await WaitEngine(service,e=>Matches(e.Title)&&!e.Playing,5);
                pauseObserved=paused is not null;
                resumeAck=await service.SetPlaybackAsync(true).WaitAsync(TimeSpan.FromSeconds(6));
                resumed=await WaitEngine(service,e=>Matches(e.Title)&&e.Playing,5);
                resumeObserved=resumed is not null;
                resumeKeptPosition=resumed is not null && paused is not null && Math.Abs(resumed.Position-paused.Position)<2.5;
                // Test navigation before seeking so a seek defect cannot make skip look broken.
                if(resumed is {CanNext:true})
                {
                    await service.SkipNextAsync().WaitAsync(TimeSpan.FromSeconds(6));
                    next=await WaitEngine(service,e=>Matches(e.Title,TrackB),6);
                    if(next is { Playing:false }) next=(await WaitEngine(service,e=>Matches(e.Title,TrackB)&&e.Playing,5)) ?? next;
                    if(next is {Playing:true}) {
                        await service.SkipPreviousAsync().WaitAsync(TimeSpan.FromSeconds(6));
                        previous=await WaitEngine(service,e=>Matches(e.Title)&&e.Playing,6);
                    }
                }
                var beforeSeek=Read(service);
                if(beforeSeek is {Playing:true,CanSeek:true,Duration:>50,Position:<41})
                {
                    var expected=beforeSeek.Title;
                    await service.SeekAsync(47).WaitAsync(TimeSpan.FromSeconds(6));
                    sought=await WaitEngine(service,e=>Matches(e.Title,expected)&&e.Position>44&&e.Position<59,6);
                    seekObserved=sought is not null;
                    seekKeptPlaying=sought?.Playing==true;
                }
            }
            catch(Exception e) { Log(new { stage="command-error",type=e.GetType().Name,hresult=e.HResult }); }
        }
        Log(new { stage="result",player=Key,transportEvaluated=Key!="musicplayer2",
            nativeManager=native is not null,nativeFixture=lastNative is not null,nativePlaying=lastNative?.Playback=="Playing",elapsedNative,
            melosFixture=lastEngine is not null,melosPlaying=lastEngine?.Playing==true,elapsedEngine,
            pauseAck,pauseObserved,resumeAck,resumeObserved,resumeKeptPosition,seekObserved,seekKeptPlaying,
            nextObserved=next is not null,nextPlaying=next?.Playing==true,previousObserved=previous is not null,
            paused,resumed,sought,next,previous,
            lastNative,lastEngine
        });
    }

    [STAThread] static int Main(string[] args)
    {
        if(args.Length==5 && args[0]=="--aimp-ab")
        {
            Key="aimp";
            return RunWpf(()=>RunAimpAb(args[1..]));
        }
        if(args.Length!=1 || args[0] is not ("aimp" or "foobar" or "vlc" or "edge" or "chrome" or "brave" or "apple" or "musicplayer2")) return 2;
        Key=args[0];
        return RunWpf(Run);
    }

    static int RunWpf(Func<Task> operation)
    {
        var app=new Application { ShutdownMode=ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.BeginInvoke(new Action(async () =>
        {
            try { await operation(); app.Shutdown(0); }
            catch(Exception e) { Log(new { stage="probe-error",error=e.ToString() }); app.Shutdown(3); }
        }),DispatcherPriority.Normal);
        return app.Run();
    }
}
