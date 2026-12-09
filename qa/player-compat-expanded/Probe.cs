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

static class ExpandedPlayerProbe
{
    const string A="MelosQA-Tone-Alpha", B="MelosQA-Tone-Beta";
    static string appKey="";
    record Native(string Id,string Title,string Playback,double Position,double Length,bool Play,bool Pause,bool Next,bool Seek);
    record Bus(string Id,string Title,bool Playing,double Position,double Length,bool PlayPause,bool Next,bool Seek);
    static void Log(object v)=>Console.WriteLine(JsonSerializer.Serialize(v));
    static bool Has(string? title,string token)=>title?.Contains(token,StringComparison.OrdinalIgnoreCase)==true;
    static bool Fixture(string? title)=>Has(title,A)||Has(title,B);
    static bool Attribution(string id)
    {
        var tag=new string(id.Where(char.IsAsciiLetterOrDigit).ToArray()).ToLowerInvariant();
        string[] names=appKey switch
        {
            "lx" => ["lxmusic","lyswhut"],
            "any" => ["anylisten"],
            "musicbee" or "musicbee-plugin" => ["musicbee"],
            "pot" => ["potplayer","daumpot"],
            "qq" => ["qqmusic","tencent"],
            "netease" => ["cloudmusic","netease"],
            "kugou" => ["kugou","kgmusic","kgclient"],
            "kuwo" => ["kwmusic","kuwo","kugou"],
            "soda" => ["sodamusic","qishui"],
            "bodian" => ["bodian"],
            "spotify" => ["spotify"],
            "apple" => ["applemusic"],
            "brave" => ["brave"],
            "arc" => ["arc","thebrowsercompany"],
            _ => [appKey]
        };
        return names.Any(tag.Contains);
    }
    static async Task<Native?> ReadNative(GlobalSystemMediaTransportControlsSessionManager? m)
    {
        if(m is null)return null;
        foreach(var s in m.GetSessions())
        {
            try
            {
                var id=s.SourceAppUserModelId??"";
                var p=await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromMilliseconds(1100));
                if(!Fixture(p?.Title))continue;
                var status=s.GetPlaybackInfo();
                var timing=s.GetTimelineProperties();
                return new(id,p!.Title,status.PlaybackStatus.ToString(),(timing.Position-timing.StartTime).TotalSeconds,
                    (timing.EndTime-timing.StartTime).TotalSeconds,status.Controls.IsPlayEnabled,status.Controls.IsPauseEnabled,
                    status.Controls.IsNextEnabled,status.Controls.IsPlaybackPositionEnabled);
            }catch(TimeoutException){}catch(Exception e){Log(new{stage="native-error",hresult=e.HResult,type=e.GetType().Name});}
        }
        return null;
    }
    static Bus? ReadBus(MediaSessionService service)=>service.CurrentSnapshot is {IsConnected:true} b&&Fixture(b.Title)
        ?new(b.SourceId,b.Title,b.IsPlaying,b.Position,b.Duration,b.CanPlayPause,b.CanSkipNext,b.CanSeek):null;
    static async Task<T?> Until<T>(Func<Task<T?>> f,Func<T,bool> accepts,int ms) where T:class
    {
        var watch=Stopwatch.StartNew();
        do{var result=await f();if(result is not null&&accepts(result))return result;await Task.Delay(180);}
        while(watch.ElapsedMilliseconds<ms);
        return null;
    }
    static IMediaSourceProvider TaggedInternal(string name,params object?[] args)
    {
        // Harness only: instantiate the exact tagged internal provider; its assembly is not modified.
        var definition=typeof(MediaSessionService).Assembly.GetType("AFMediaBar.Classes.Services."+name,throwOnError:true)!;
        return (IMediaSourceProvider)(Activator.CreateInstance(definition,args)
            ??throw new InvalidOperationException("No tagged adapter: "+name));
    }
    static async Task Run(bool observeOnly)
    {
        SettingsManager.SetLyricsEnabled(false);
        var lyrics=new LyricsService();
        var c=new MediaSessionCatalog();
        var resolver=new MediaSourceProcessResolver();
        IMediaSourceProvider[] providers=appKey switch
        {
            "lx" => [new LxMusicMediaProvider(lyrics)],
            "netease" => [new NetEaseMediaProvider(lyrics)],
            "soda" => [TaggedInternal("SodaMusicMediaProvider")],
            "kuwo" => [TaggedInternal("KuwoMusicMediaProvider",lyrics,null)],
            "bodian" => [new BodianMusicMediaProvider(lyrics)],
            _=>[]
        };
        using var service=new MediaSessionService(c,new MediaSessionSelectionService(c,processResolver:resolver),
            new MediaSnapshotBuilder(lyrics),providers,new MediaSourceActivationService(resolver));
        GlobalSystemMediaTransportControlsSessionManager? m=null;
        try{m=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));}
        catch(Exception e){Log(new{stage="unavailable",hresult=e.HResult,type=e.GetType().Name});}
        var sw=Stopwatch.StartNew();
        Native? first=null,last=null;
        Bus? firstBus=null,lastBus=null;
        do
        {
            var current=await ReadNative(m);
            if(current is not null){first??=current;last=current;}
            var found=ReadBus(service);
            if(found is not null){firstBus??=found;lastBus=found;}
            if(sw.ElapsedMilliseconds>3600&&(last is {Playback:"Playing"}||lastBus is{Playing:true}))break;
            await Task.Delay(320);
        }while(sw.ElapsedMilliseconds<12500);
        bool elapsedNative=first is not null&&last!.Position-first.Position>=.35;
        bool elapsedMelos=firstBus is not null&&lastBus!.Position-firstBus.Position>=.35;
        Log(new{stage="readback",player=appKey,nativeManager=m is not null,
            windowsIds=m?.GetSessions().Select(s=>s.SourceAppUserModelId).ToArray(),first,last,firstBus,lastBus,
            matchesNativePublisher=last is not null&&Attribution(last.Id),matchesSourcePublisher=lastBus is not null&&Attribution(lastBus.Id),
            elapsedNative,elapsedMelos});
        bool pauseAck=false,resumeAck=false,nextAck=false,previousAck=false,seekAck=false;
        Native? pauseNative=null,resumeNative=null,nextNative=null,previousNative=null,seekNative=null;
        Bus? pauseBus=null,resumeBus=null,nextBus=null,previousBus=null,seekBus=null;
        if(!observeOnly&&lastBus is {Playing:true,PlayPause:true} baseline&&Attribution(baseline.Id))
        {
            try
            {
                string song=Has(baseline.Title,B)?B:A;
                string alternate=song==A?B:A;
                pauseAck=await service.SetPlaybackAsync(false).WaitAsync(TimeSpan.FromSeconds(5));
                if(last is not null)pauseNative=await Until(()=>ReadNative(m), s=>Has(s.Title,song)&&s.Playback=="Paused",5300);
                pauseBus=await Until(()=>Task.FromResult(ReadBus(service)),s=>Has(s.Title,song)&&!s.Playing,3300);
                resumeAck=await service.SetPlaybackAsync(true).WaitAsync(TimeSpan.FromSeconds(5));
                if(last is not null)resumeNative=await Until(()=>ReadNative(m),s=>Has(s.Title,song)&&s.Playback=="Playing",5300);
                resumeBus=await Until(()=>Task.FromResult(ReadBus(service)),s=>Has(s.Title,song)&&s.Playing,3300);
                if(resumeBus is {Next:true})
                {
                    await service.SkipNextAsync().WaitAsync(TimeSpan.FromSeconds(5));nextAck=true;
                    if(last is not null)nextNative=await Until(()=>ReadNative(m),s=>Has(s.Title,alternate),4400);
                    nextBus=await Until(()=>Task.FromResult(ReadBus(service)),s=>Has(s.Title,alternate),3200);
                    if(nextBus is not null)
                    {
                        await service.SkipPreviousAsync().WaitAsync(TimeSpan.FromSeconds(5));previousAck=true;
                        if(last is not null)previousNative=await Until(()=>ReadNative(m),s=>Has(s.Title,song),4400);
                        previousBus=await Until(()=>Task.FromResult(ReadBus(service)),s=>Has(s.Title,song),3200);
                    }
                }
                if(ReadBus(service) is {Position:<41,Length:>50,Seek:true} current)
                {
                    await service.SeekAsync(47).WaitAsync(TimeSpan.FromSeconds(5));seekAck=true;
                    if(last is not null)seekNative=await Until(()=>ReadNative(m),s=>s.Id==last.Id&&s.Title==current.Title&&s.Position is >=44 and <=55,4500);
                    seekBus=await Until(()=>Task.FromResult(ReadBus(service)),s=>s.Id==current.Id&&s.Title==current.Title&&s.Position is >=44 and <=55,3200);
                }
            }catch(Exception e){Log(new{stage="transport-error",hresult=e.HResult,type=e.GetType().Name});}
        }
        Log(new{stage="result",player=appKey,observeOnly,nativeFixture=last is not null,windowsPlaying=last?.Playback=="Playing",
            engineFixture=lastBus is not null,enginePlaying=lastBus?.Playing==true,elapsedNative,elapsedMelos,last,lastBus,
            pauseAck,resumeAck,nextAck,previousAck,seekAck,pauseNative,resumeNative,nextNative,previousNative,seekNative,
            pauseBus,resumeBus,nextBus,previousBus,seekBus,
            note="Ack is not evidence of player response; Windows, source readback, renderer and audio endpoint are reported separately"});
    }
    [STAThread] static int Main(string[] args)
    {
        if(args.Length is <1 or >2 || Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")return 2;
        appKey=args[0];
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Dispatcher.BeginInvoke(new Action(async ()=>{
            try{await Run(args.Length==2&&args[1]=="--inspect");app.Shutdown(0);}
            catch(Exception e){Log(new{stage="error",exception=e.ToString()});app.Shutdown(3);}
        }),DispatcherPriority.Normal);
        return app.Run();
    }
}
