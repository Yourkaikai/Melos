using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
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

static partial class PassiveAimpProbe
{
    const string Title = "MelosQA-Tone-Alpha";
    const uint Command=0x0400+0x75, Property=0x0400+0x77;
    const int Play=13, PlayPause=14, Stop=16, State=0x40, Position=0x20, Duration=0x30;
    const int Playing=2, Paused=1;
    record Raw(string Path,int State,long Ms,long LengthMs);
    record Layer(string Id,string Title,bool Playing,double Seconds,DateTimeOffset Clock);
    record Observation(long T,Raw Raw,Layer? Provider,Layer? Published);
    static Process owner=null!;
    static string fixture=null!,exe=null!;
    static MediaSnapshot? providerSnapshot;
    static void Log(object p) => Console.WriteLine(JsonSerializer.Serialize(p));
    static bool Same(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    static bool IsFixture(MediaSnapshot? s)=>s is { IsConnected:true, SourceId:"AIMP.exe" } &&
        s.Title.Contains(Title,StringComparison.OrdinalIgnoreCase);
    static Layer? Shape(MediaSnapshot? s)=>s is null?null:new(s.SourceId,s.Title,s.IsPlaying,s.Position,s.TimelineUpdatedAt);
    static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
    static long Query(uint msg,nuint action)
    {
        var hwnd=FindWindowW("AIMP2_RemoteInfo",null);
        _=GetWindowThreadProcessId(hwnd,out uint pid);
        Check(hwnd!=0 && pid==owner.Id && !owner.HasExited,"AIMP Remote HWND ownership failed");
        Check(SendMessageTimeoutW(hwnd,msg,action,0,3,600,out var v)!=0,"AIMP documented local Remote request timed out");
        return unchecked((long)v);
    }
    static string CurrentFile()
    {
        using var file=MemoryMappedFile.OpenExisting("AIMP2_RemoteInfo",MemoryMappedFileRights.Read);
        using var data=file.CreateViewAccessor(0,2048,MemoryMappedFileAccess.Read);
        uint album=data.ReadUInt32(40),artist=data.ReadUInt32(44),date=data.ReadUInt32(48),length=data.ReadUInt32(52);
        if(album>512||artist>512||date>512||length>512||length==0)return "";
        long offset=88+2L*(album+artist+date);
        if(offset+length*2>2048)return "";
        var bytes=new byte[checked((int)length*2)];data.ReadArray(offset,bytes,0,bytes.Length);
        return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
    }
    static Raw Player()=>new(CurrentFile(),checked((int)Query(Property,State)),Query(Property,Position),Query(Property,Duration));
    static async Task<Raw> Await(Func<Raw,bool> condition,int limit,string phase)
    {
        var watch=Stopwatch.StartNew();
        var p=Player();
        while(!condition(p) && watch.ElapsedMilliseconds<limit){await Task.Delay(26);p=Player();}
        Check(condition(p),phase+": "+p);
        return p;
    }
    static async Task<bool> TryOne(MediaSessionService melos,int repeat,bool cli,bool waitActualProviderPause)
    {
        // From zero, normal playback. No position setter is used anywhere in this probe.
        Query(Command,Stop);
        await Await(p=>p.State!=Playing,2500,"pre-trial stop");
        Query(Command,Play);
        await Await(p=>Same(p.Path,fixture)&&p.State==Playing&&p.Ms<=800&&p.LengthMs>100000,3000,"from-zero playback");
        await Await(p=>Same(p.Path,fixture)&&p.State==Playing&&p.Ms>=5850&&p.Ms<=6450,8000,"natural play to six seconds");
        var okay=await melos.SetPlaybackAsync(false).WaitAsync(TimeSpan.FromSeconds(5));
        Check(okay,"tagged Melos pause dispatch");
        var paused=await Await(p=>Same(p.Path,fixture)&&p.State==Paused&&p.Ms>=5800&&p.Ms<=6800,3000,"independent actual pause");
        var pausedProviderBefore=Shape(providerSnapshot);
        var pausedPublishedBefore=Shape(melos.CurrentSnapshot);
        if(waitActualProviderPause)
        {
            var waiting=Stopwatch.StartNew();
            while(waiting.ElapsedMilliseconds<2300 &&
                !(IsFixture(providerSnapshot) && providerSnapshot is { IsPlaying:false })) await Task.Delay(34);
            Check(IsFixture(providerSnapshot)&&providerSnapshot is {IsPlaying:false},"never saw a genuine AIMP provider pause");
        }
        Check(Player().State==Paused && Same(CurrentFile(),fixture),"must still be on the same independently verified paused track");
        var issued=DateTimeOffset.UtcNow;
        var time=Stopwatch.StartNew();
        if(cli)
        {
            using var p=Process.Start(new ProcessStartInfo(exe,"/PLAYPAUSE"){
                UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)!
            }) ?? throw new InvalidOperationException("Could not invoke native client");
        }
        else Query(Command,PlayPause);
        var result=new List<Observation>();
        do
        {
            result.Add(new(time.ElapsedMilliseconds,Player(),Shape(providerSnapshot),Shape(melos.CurrentSnapshot)));
            if(time.ElapsedMilliseconds>=2450)break;
            await Task.Delay(50);
        }while(true);
        bool Track(Layer? s)=>s is { Id:"AIMP.exe" } && s.Title.Contains(Title,StringComparison.OrdinalIgnoreCase);
        var raw=result.FirstOrDefault(o=>Same(o.Raw.Path,fixture)&&o.Raw.State==Playing&&o.Raw.Ms>paused.Ms-300);
        var provider=result.FirstOrDefault(o=>Track(o.Provider)&&o.Provider is {Playing:true} p&&p.Clock>=issued);
        var published=provider is null?null:result.FirstOrDefault(o=>o.T>=provider.T&&Track(o.Published)&&o.Published is {Playing:true} p&&p.Clock>=issued);
        var latest=result.Last();
        bool valid=raw is not null && provider is not null && Same(latest.Raw.Path,fixture) &&
            latest.Raw.State==Playing && latest.Raw.Ms>paused.Ms+1400 && Track(latest.Provider)&&latest.Provider?.Playing==true;
        var lag=provider is null||published is null?(long?)null:published.T-provider.T;
        bool passed=valid && lag<=500 && Track(latest.Published)&&latest.Published?.Playing==true &&
            Math.Abs(latest.Published.Seconds*1000-latest.Raw.Ms)<=900;
        Log(new {stage="three-layers",repeat,route=cli?"AIMP native /PLAYPAUSE":"official guarded AIMP Remote PlayPause",
            waitActualProviderPause,paused,pausedProviderBefore,pausedPublishedBefore,
            firstActual=raw?.T,firstProvider=provider?.T,firstPublished=published?.T,lag,
            latest, valid,passed, samples=result});
        Check(valid,"No actual player and provider resume; not a valid stale-presentation test.");
        return passed;
    }

    static void BindOwnedPlayer(string[] a)
    {
        Check(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted","Isolated hosted QA only");
        owner=Process.GetProcessById(int.Parse(a[0]));exe=Path.GetFullPath(a[1]);fixture=Path.GetFullPath(a[2]);
        var root=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")!);
        Check(new[]{exe,fixture}.All(p=>Path.GetRelativePath(root,p) is var rel &&
            !Path.IsPathRooted(rel)&&!rel.StartsWith("..",StringComparison.Ordinal)),"paths must belong to this test");
        Check(owner.SessionId==Process.GetCurrentProcess().SessionId && Same(owner.MainModule?.FileName??"",exe) &&
            Same(Path.GetFileName(exe),"AIMP.exe") && FileVersionInfo.GetVersionInfo(exe).FileVersion!.Contains("2731"),
            "AIMP is not the expected official same-session executable");
    }

    static async Task<int> Run(string[] a)
    {
        BindOwnedPlayer(a);
        SettingsManager.SetLyricsEnabled(false);
        var lyrics=new LyricsService();
        var catalog=new MediaSessionCatalog();
        var resolver=new MediaSourceProcessResolver();
        var provider=new AimpMediaProvider(lyrics);
        // Subscribe before constructing MediaSessionService: this is raw provider publication,
        // before source selection or the common playback expectation logic.
        provider.SnapshotChanged += (_,s)=>providerSnapshot=s;
        using var service=new MediaSessionService(catalog,new MediaSessionSelectionService(catalog,processResolver:resolver),
            new MediaSnapshotBuilder(lyrics),[provider],new MediaSourceActivationService(resolver));
        await Await(p=>p.State==Playing&&Same(p.Path,fixture),3500,"initial owned AIMP playback");
        var sdk=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var aimpWindowsSessions=sdk.GetSessions().Where(s=>s.SourceAppUserModelId.Contains("aimp",StringComparison.OrdinalIgnoreCase))
            .Select(s=>s.SourceAppUserModelId).ToArray();
        Log(new{stage="initial",actualWindowsSources=aimpWindowsSessions,
            mode="independent SDK read, then actual production provider event and resolved snapshot",build=typeof(MediaSessionService).Assembly.GetName().Version});
        // Fast passive resume and a positive control with a fully delivered pause.
        var results=new List<bool>();
        foreach(var (round,cli,wait) in new (int,bool,bool)[]{(1,true,false),(2,false,false),(3,true,false),(4,true,true)})
            results.Add(await TryOne(service,round,cli,wait));
        bool pass=results.All(value=>value);
        Log(new {stage="aimp-passive-result",pass,rounds=results,actualWindowsSources=aimpWindowsSessions});
        return pass?0:4;
    }
    [STAThread] static int Main(string[] args)
    {
        if(args.Length==4&&args[3]=="--ui") return StartUi(args);
        if(args.Length!=3)return 2;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        app.Dispatcher.BeginInvoke(new Action(async()=>{
            try { app.Shutdown(await Run(args)); }
            catch(Exception e){Log(new{stage="invalid",error=e.ToString()});app.Shutdown(3);}
        }),DispatcherPriority.Normal);
        return app.Run();
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]static extern nint FindWindowW(string cls,string? caption);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll",SetLastError=true,ExactSpelling=true)]
    static extern nint SendMessageTimeoutW(nint hwnd,uint msg,nuint wParam,nint lParam,uint flags,uint milliseconds,out nuint result);
}
