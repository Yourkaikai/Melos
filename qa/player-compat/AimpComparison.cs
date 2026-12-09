using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using AFMediaBar.Classes.Abstractions;
using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Services.Audio;
using AFMediaBar.Classes.Services.Lyrics;
using AFMediaBar.Classes.Settings;
using Windows.Media.Control;

static partial class PlayerProbe
{
    // Values from the original, publisher-SHA-pinned 5.40 SDK apiRemote header.
    // Only this program's freshly installed test AIMP process is accepted as the owner.
    private sealed class AimpAb
    {
        const uint WmCommand=0x0400+0x75, WmProperty=0x0400+0x77;
        const int Pos=0x20, Duration=0x30, State=0x40, Set=1;
        const int Play=13, PlayPause=14, Pause=15, Stop=16, Next=17, Previous=18;
        const int Playing=2, Paused=1;
        readonly Process owned;
        readonly string exe, alpha, beta;
        readonly MediaSessionService melos;
        GlobalSystemMediaTransportControlsSessionManager? native;
        readonly Stopwatch clock=Stopwatch.StartNew();
        record Reading(long At, int State, long Position, long Duration, string Path);
        record Trial(string Family, int Round, string Which, string Route, Reading Before,
            Reading? FirstPlaying, Reading Last, string Result, Reading[] Samples);

        public AimpAb(string[] args,MediaSessionService service)
        {
            if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
               Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")
                throw new InvalidOperationException("Disposable Github-hosted runner required");
            owned=Process.GetProcessById(int.Parse(args[0]));
            exe=Path.GetFullPath(args[1]); alpha=Path.GetFullPath(args[2]); beta=Path.GetFullPath(args[3]); melos=service;
            var temp=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP") ?? throw new InvalidOperationException("Runner temp absent"));
            if(!new[] { exe,alpha,beta }.All(p=>Path.GetRelativePath(temp,p) is var relative &&
                    !relative.StartsWith("..",StringComparison.Ordinal) && !Path.IsPathRooted(relative)) ||
                !string.Equals(exe,owned.MainModule?.FileName,StringComparison.OrdinalIgnoreCase) ||
                owned.SessionId!=Process.GetCurrentProcess().SessionId ||
                !string.Equals(Path.GetFileName(exe),"AIMP.exe",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Candidate is not the installed, same-session AIMP on this disposable runner");
            if(!(FileVersionInfo.GetVersionInfo(exe).FileVersion?.Contains("2731")==true))
                throw new InvalidOperationException("Player build is not the pinned 5.40.2731");
        }
        static bool Same(string a,string b) => string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
        static bool In(long x,long lo,long hi) => x>=lo && x<=hi;
        static void Check(bool ok,string what){if(!ok)throw new InvalidOperationException(what);}
        static uint OwnedBy(nint window){GetWindowThreadProcessId(window,out uint pid);return pid;}
        nint Remote()
        {
            var h=FindWindowW("AIMP2_RemoteInfo",null);
            Check(h!=0 && OwnedBy(h)==owned.Id && !owned.HasExited,"No active remote window for our AIMP instance");
            return h;
        }
        long Message(uint msg,nuint p,nint arg=0)
        {
            var window=Remote();
            if(SendMessageTimeoutW(window,msg,p,arg,0x1|0x2,600,out var result)==0)
                throw new InvalidOperationException($"AIMP SDK query/transport did not complete: {Marshal.GetLastWin32Error()}");
            return unchecked((long)result);
        }
        void Command(int id)=>Message(WmCommand,(nuint)id);
        long Property(int id)=>Message(WmProperty,(nuint)id);
        void Position(long ms)=>Message(WmProperty,(nuint)(Pos|Set),(nint)ms);

        static string PlayerPath()
        {
            // Read only the SDK's published shared-media filename (not process memory, no write).
            using var map=MemoryMappedFile.OpenExisting("AIMP2_RemoteInfo",MemoryMappedFileRights.Read);
            using var r=map.CreateViewAccessor(0,2048,MemoryMappedFileAccess.Read);
            // 5.40 uses six UTF-16 string sizes at offset 40 and appends values after the 88-byte wire header.
            uint a=r.ReadUInt32(40), b=r.ReadUInt32(44), c=r.ReadUInt32(48), n=r.ReadUInt32(52);
            if (a>512 || b>512 || c>512 || n>512 || n==0) return "";
            var start=88L+2L*(a+b+c);
            var length=checked((int)n*2);
            if (start+length>2048) return "";
            byte[] raw=new byte[length];r.ReadArray(start,raw,0,length);
            return Encoding.Unicode.GetString(raw).TrimEnd('\0');
        }
        Reading Read()
        {
            int state=checked((int)Property(State));
            long pos=Property(Pos), duration=Property(Duration);
            return new(clock.ElapsedMilliseconds,state,pos,duration,PlayerPath());
        }
        async Task<Reading> Wait(Func<Reading,bool> predicate,int millis,string what)
        {
            var t=Stopwatch.StartNew(); Reading result=Read();
            while(!predicate(result) && t.ElapsedMilliseconds<millis) { await Task.Delay(35); result=Read(); }
            Check(predicate(result),what+"; last independent SDK state: "+result);
            return result;
        }
        async Task<Reading> PrepareAlpha()
        {
            var before=Read();
            if(Same(before.Path,beta)) {
                Position(0);
                Command(Previous);
                await Task.Delay(240);
                if(Same(PlayerPath(),beta)) Command(Previous);
                await Wait(r=>Same(r.Path,alpha),3000,"restoring the first playlist item");
            }
            await Wait(r=>Same(r.Path,alpha),2500,"first known WAV selected");
            if(Read().State!=Playing) {
                Command(Play);
                await Wait(r=>r.State==Playing && Same(r.Path,alpha),2500,"player did not start the first WAV");
            }
            Command(Pause);
            await Wait(r=>r.State==Paused && Same(r.Path,alpha),2500,"preparation did not pause");
            Position(6000);
            await Wait(r=>r.State==Paused && Same(r.Path,alpha) && In(r.Position,5850,6150),2500,"not paused at the common 6-second arm baseline");
            await Task.Delay(125);
            var prepared=Read();
            Check(prepared.State==Paused && Same(prepared.Path,alpha) && In(prepared.Position,5850,6150),"unstable baseline");
            return prepared;
        }

        void NativeCli(string argument)
        {
            Check(!owned.HasExited,"test player no longer running");
            // Only a normal, documented action of the pinned AIMP client, never another process.
            using var cmd=Process.Start(new ProcessStartInfo(exe,argument) {
                UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(exe)!
            }) ?? throw new InvalidOperationException("Cannot call the normal AIMP command line");
        }
        bool UiInvoke(bool isNext)
        {
            try {
                var cond=new PropertyCondition(AutomationElement.ProcessIdProperty,owned.Id);
                foreach(AutomationElement win in AutomationElement.RootElement.FindAll(TreeScope.Children,cond))
                {
                    if (win.Current.IsOffscreen) continue;
                    var button=new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button);
                    foreach(AutomationElement control in win.FindAll(TreeScope.Descendants,button))
                    {
                        if (control.Current.IsOffscreen || !control.Current.IsEnabled) continue;
                        var name=control.Current.Name.Trim();
                        var label=isNext ? @"^(next( (song|track))?|下一首|следующий( трек)?)$"
                            : @"^(play|resume|play\s*/\s*pause|播放|继续|воспроизвести)$";
                        if (!Regex.IsMatch(name,label,RegexOptions.IgnoreCase)) continue;
                        if(control.TryGetCurrentPattern(InvokePattern.Pattern,out object pattern)) {
                            ((InvokePattern)pattern).Invoke();
                            return true;
                        }
                    }
                }
            } catch (ElementNotAvailableException) {}
            return false;
        }
        bool SpaceOnOwnedForeground()
        {
            var ownerCondition=new PropertyCondition(AutomationElement.ProcessIdProperty,owned.Id);
            foreach(AutomationElement win in AutomationElement.RootElement.FindAll(TreeScope.Children,ownerCondition))
            {
                nint h=win.Current.NativeWindowHandle;
                if (h==0 || OwnedBy(h)!=owned.Id || win.Current.IsOffscreen || !IsWindowVisible(h))
                    continue;
                if (!string.Equals(win.Current.Name,"AIMP",StringComparison.OrdinalIgnoreCase) &&
                    !win.Current.ClassName.Contains("AIMP",StringComparison.OrdinalIgnoreCase)) continue;
                SetForegroundWindow(h);
                if(OwnedBy(GetForegroundWindow())!=owned.Id) continue;
                // This is the same Space keystroke as the foreground user's play/pause shortcut.
                keybd_event(0x20,0,0,0);
                keybd_event(0x20,0,2,0);
                return true;
            }
            return false;
        }
        async Task<string> NativeAction(bool next)
        {
            if(UiInvoke(next)) return next?"AIMP-native-button-next":"AIMP-native-button-play";
            if(!next && SpaceOnOwnedForeground()) return "AIMP-native-foreground-space";
            NativeCli(next?"/NEXT":"/PLAYPAUSE");
            await Task.Delay(30);
            return next?"AIMP-native-CLI-NEXT (UI not exposed)":"AIMP-native-CLI-PLAYPAUSE (UI not exposed)";
        }
        async Task<GlobalSystemMediaTransportControlsSession?> SameNativeSession(string titlePart)
        {
            if(native is null) return null;
            foreach (var s in native.GetSessions()) {
                try {
                    if (!Belongs(s.SourceAppUserModelId)) continue;
                    var value=await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
                    if (Matches(value.Title,titlePart)) return s;
                } catch (Exception e) { Log(new {stage="aimp-native-query-error",hresult=e.HResult}); }
            }
            return null;
        }
        async Task<Trial> TryResume(int round,string arm)
        {
            var before=await PrepareAlpha();
            GlobalSystemMediaTransportControlsSession? smtc=null;
            if(arm=="melos") {
                var ready=await WaitEngine(melos,e=>Matches(e.Title)&&!e.Playing,4);
                Check(ready is not null && Read().State==Paused,"Melos did not select the same independently-confirmed paused fixture");
            }
            if(arm=="smtc") {
                smtc=await SameNativeSession(TrackA);
                Check(smtc is not null,"same-source AIMP SMTC session disappeared");
            }
            before=Read();
            Check(before.State==Paused && Same(before.Path,alpha) && In(before.Position,5850,6150),"action was not armed at the independent paused baseline");
            async Task<string> Issue() {
                switch(arm) {
                    case "native": return await NativeAction(false);
                    case "melos":
                        bool accepted=await melos.SetPlaybackAsync(true).WaitAsync(TimeSpan.FromSeconds(5));
                        return "Melos V1.4.2 specialized Remote Play; accepted="+accepted;
                    case "guarded-sdk":
                        Check(Read().State==Paused && Same(PlayerPath(),alpha),"never toggle unless the exact target is paused");
                        Command(PlayPause); return "AIMP SDK PlayPause after exact-track/paused check";
                    case "smtc":
                        bool worked=await smtc!.TryPlayAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
                        return "actual same-source Windows session TryPlayAsync; accepted="+worked;
                    default: throw new InvalidOperationException("Unexpected action");
                }
            }
            // Start player-side observation without waiting for Melos's acknowledgement.
            var send=Issue();
            var samples=await Collect();
            var route=await send;
            var first=samples.FirstOrDefault(v=>v.State==Playing&&Same(v.Path,alpha));
            var latest=samples.Last();
            string result=first is null ? "not-playing" : first.Position<1000 ? "restarted-near-zero" :
                Same(latest.Path,alpha) && latest.State==Playing && latest.Position>=before.Position+1000 &&
                first.Position>=before.Position-350 && first.Position<=before.Position+900 ? "continued-from-pause" : "inconclusive";
            return new("resume",round,arm,route,before,first,latest,result,samples);
        }
        async Task<Reading[]> Collect()
        {
            var t=Stopwatch.StartNew(); var result=new List<Reading>();
            do { result.Add(Read()); if(t.ElapsedMilliseconds>=2100) break; await Task.Delay(150); } while(true);
            return result.ToArray();
        }
        async Task<Trial> TryNext(int round,string arm)
        {
            await PrepareAlpha();
            Command(PlayPause);
            var before=await Wait(r=>r.State==Playing && Same(r.Path,alpha),2500,"next test did not start from a playing A");
            if(arm=="melos") {
                var mode=await WaitEngine(melos,e=>Matches(e.Title)&&e.Playing,4);
                Check(mode is not null && Same(PlayerPath(),alpha) && Read().State==Playing,"Melos not starting Next on same playing A");
            }
            before=Read();
            async Task<string> Issue() {
                if(arm=="native") return await NativeAction(true);
                await melos.SkipNextAsync().WaitAsync(TimeSpan.FromSeconds(5));
                return "Melos V1.4.2 specialized Remote Next";
            }
            var send=Issue();
            var samples=await Collect();
            var route=await send;
            var first=samples.FirstOrDefault(v=>v.State==Playing&&Same(v.Path,beta));
            var last=samples.Last();
            var category=!Same(last.Path,beta) ? "no-next-confirmed" : first is not null &&
                last.State==Playing && last.Position>=1000 ? "next-playing" : "next-selected-not-playing";
            return new("next",round,arm,route,before,first,last,category,samples);
        }
        record NaturalSample(long ElapsedMs,Reading Player,Engine? Snapshot);
        record NaturalTrial(int Round,string Action,string Route,Reading Before,Engine? BeforeSnapshot,
            NaturalSample? FirstRealPlaying,NaturalSample? FirstTaggedPlaying,NaturalSample? FirstAgreement,
            bool RealRestarted, bool TaggedZeroWhilePlayerNotZero, bool TaggedDelayedPlaying,
            NaturalSample Final, NaturalSample[] Samples);

        async Task<Reading> PlayAlphaNaturallyThenPause()
        {
            if(Same(PlayerPath(),beta)) {
                Position(0);
                Command(Previous);
                await Task.Delay(220);
                if(Same(PlayerPath(),beta)) Command(Previous);
                await Wait(r=>Same(r.Path,alpha),3000,"naturally replaying the known first waveform");
            }
            Command(Stop);
            await Wait(r=>r.State!=Playing,2300,"reset to the native stopped baseline");
            Command(Play);
            await Wait(r=>Same(r.Path,alpha)&&r.State==Playing&&In(r.Position,0,800),2700,"same A started from zero");
            await Wait(r=>Same(r.Path,alpha)&&r.State==Playing&&In(r.Position,5850,6400),7500,"same A played naturally to the baseline");
            // Reproduce the original Melos action. Do not seek once pause has been requested.
            var acknowledged=await melos.SetPlaybackAsync(false).WaitAsync(TimeSpan.FromSeconds(5));
            Check(acknowledged,"tagged Melos pause did not acknowledge");
            await Wait(r=>Same(r.Path,alpha)&&r.State==Paused&&In(r.Position,5800,6750),2800,"the SDK must confirm actual unseeked pause near 6 seconds");
            var displayed=await WaitEngine(melos,e=>Matches(e.Title)&&!e.Playing,4);
            Check(displayed is not null,"tagged Melos did not publish the actual pause before the next action");
            return Read();
        }

        async Task<NaturalTrial> TraceNatural(int round,string operation,string arm)
        {
            await PlayAlphaNaturallyThenPause();
            string wanted=alpha,title=TrackA;
            if(operation=="next") {
                bool accepted=await melos.SetPlaybackAsync(true).WaitAsync(TimeSpan.FromSeconds(5));
                Check(accepted,"natural Next setup failed to resume");
                await Wait(r=>Same(r.Path,alpha)&&r.State==Playing,2200,"natural Next setup never resumed");
                var confirmed=await WaitEngine(melos,e=>Matches(e.Title)&&e.Playing,4);
                Check(confirmed is not null,"natural Next setup lacks tagged playing snapshot");
                wanted=beta; title=TrackB;
            }
            var before=Read(); var tagBefore=PlayerProbe.Read(melos);
            Check(Same(before.Path,alpha) && before.State==(operation=="next"?Playing:Paused),
                "the pre-command player identity/state unexpectedly changed");
            Stopwatch latency=Stopwatch.StartNew();
            async Task<string> Issue() {
                if(arm=="native-cli") {
                    NativeCli(operation=="next"?"/NEXT":"/PLAYPAUSE");
                    return "AIMP documented native CLI "+(operation=="next"?"/NEXT":"/PLAYPAUSE");
                }
                if(arm=="guarded-sdk") {
                    Check(Same(PlayerPath(),alpha) && Read().State==Paused,"same-track paused state required for toggle");
                    Command(PlayPause);
                    return "AIMP SDK PlayPause on freshly confirmed paused fixture";
                }
                if(operation=="next") {
                    await melos.SkipNextAsync().WaitAsync(TimeSpan.FromSeconds(5));
                    return "Melos V1.4.2 provider Next";
                }
                bool accepted=await melos.SetPlaybackAsync(true).WaitAsync(TimeSpan.FromSeconds(5));
                return "Melos V1.4.2 provider Play; accepted="+accepted;
            }
            var sending=Issue();
            var observations=new List<NaturalSample>();
            do {
                var raw=Read(); var displayed=PlayerProbe.Read(melos);
                observations.Add(new(latency.ElapsedMilliseconds,raw,displayed));
                if(latency.ElapsedMilliseconds>=2400) break;
                await Task.Delay(50);
            } while(true);
            var route=await sending;
            var firstRaw=observations.FirstOrDefault(x=>Same(x.Player.Path,wanted)&&x.Player.State==Playing);
            var firstTagged=observations.FirstOrDefault(x=>x.Snapshot is { Playing:true } displayed&&Matches(displayed.Title,title));
            var agreement=observations.FirstOrDefault(x=>Same(x.Player.Path,wanted)&&x.Player.State==Playing&&
                x.Snapshot is { Playing:true } displayed && Matches(displayed.Title,title) &&
                Math.Abs(displayed.Position*1000-x.Player.Position)<=550);
            bool zeroThoughNotZero=observations.Any(x=>x.Player.Position>=5000 && Same(x.Player.Path,alpha)&&x.Player.State==Playing&&
                x.Snapshot is { Playing:true,Position:<0.20 } shown&&Matches(shown.Title,TrackA));
            return new(round,operation,route,before,tagBefore,firstRaw,firstTagged,agreement,
                operation=="resume"&&firstRaw?.Player.Position<1000,
                zeroThoughNotZero,
                firstRaw is not null && (firstTagged is null || firstTagged.ElapsedMs-firstRaw.ElapsedMs>=300),
                observations.Last(),observations.ToArray());
        }

        async Task RunNaturalProtocol()
        {
            var trials=new List<NaturalTrial>();
            string[][] arms=[["native-cli","melos","guarded-sdk"],["guarded-sdk","melos","native-cli"]];
            for(int round=1;round<=arms.Length;round++)
                foreach(string arm in arms[round-1]) {
                    var trial=await TraceNatural(round,"resume",arm); trials.Add(trial);
                    Log(new {stage="aimp-natural-samples",trial});
                }
            foreach(string arm in new[]{"native-cli","melos"}) {
                var trial=await TraceNatural(1,"next",arm); trials.Add(trial);
                Log(new {stage="aimp-natural-samples",trial});
            }
            Log(new {stage="aimp-natural-result",trials=trials.Select(x=>new{x.Action,x.Round,x.Route,
                pausedOrPlayingMillis=x.Before.Position,firstRawMillis=x.FirstRealPlaying?.Player.Position,
                firstRawLatencyMs=x.FirstRealPlaying?.ElapsedMs,firstTaggedSeconds=x.FirstTaggedPlaying?.Snapshot?.Position,
                firstTaggedLatencyMs=x.FirstTaggedPlaying?.ElapsedMs,firstAgreementLatencyMs=x.FirstAgreement?.ElapsedMs,
                x.RealRestarted,x.TaggedZeroWhilePlayerNotZero,x.TaggedDelayedPlaying,
                finalRawState=x.Final.Player.State,finalRawMillis=x.Final.Player.Position,finalTaggedPlaying=x.Final.Snapshot?.Playing,
                finalTaggedSeconds=x.Final.Snapshot?.Position})});
        }

        public async Task Execute()
        {
            try { native=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch(Exception e) { Log(new {stage="aimp-native-manager-error",hresult=e.HResult}); }
            await Wait(r=>Same(r.Path,alpha)&&r.State==Playing,4500,"initial AIMP track was not playing");
            var actualSmtc=await SameNativeSession(TrackA);
            Log(new {stage="aimp-real-smtc",managerAvailable=native is not null,sameSourceFixture=actualSmtc is not null,
                id=actualSmtc?.SourceAppUserModelId,detail="queried while official AIMP was playing our exact alpha WAV"});
            NativeCli("/RESTORE");
            await Task.Delay(250);
            var resume=new List<Trial>();
            string[][] orders=[["native","melos","guarded-sdk"],["melos","guarded-sdk","native"],["guarded-sdk","native","melos"]];
            for(int round=1;round<=orders.Length;round++)
                foreach(string arm in orders[round-1]) {
                    var run=await TryResume(round,arm); resume.Add(run); Log(new {stage="aimp-ab-trial",trial=run});
                }
            if(actualSmtc is not null) { var run=await TryResume(1,"smtc"); resume.Add(run); Log(new {stage="aimp-ab-trial",trial=run}); }
            var next=new List<Trial>();
            for(int round=1;round<=2;round++)
                foreach(string arm in (round==1 ? new[]{"native","melos"} : new[]{"melos","native"})) {
                    var run=await TryNext(round,arm); next.Add(run); Log(new {stage="aimp-ab-trial",trial=run});
                }
            Log(new {stage="aimp-ab-result",resume=resume.Select(x=>new{x.Round,x.Which,x.Route,pausedMs=x.Before.Position,
                firstPlayingMs=x.FirstPlaying?.Position,lastMs=x.Last.Position,x.Result}),next=next.Select(x=>new{x.Round,x.Which,x.Route,x.Result,lastMs=x.Last.Position})});
            await RunNaturalProtocol();
        }
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
        static extern nint FindWindowW(string cls,string? caption);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(nint h,out uint pid);
        [DllImport("user32.dll",SetLastError=true,ExactSpelling=true)]
        static extern nint SendMessageTimeoutW(nint hwnd,uint msg,nuint wParam,nint lParam,uint flags,uint milliseconds,out nuint result);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
        [DllImport("user32.dll")] static extern nint GetForegroundWindow();
        [DllImport("user32.dll")] static extern void keybd_event(byte vk,byte scan,uint flags,nuint extra);
    }

    static async Task RunAimpAb(string[] args)
    {
        var lyrics=new LyricsService();
        SettingsManager.SetLyricsEnabled(false);
        var catalog=new MediaSessionCatalog();
        var resolver=new MediaSourceProcessResolver();
        var selection=new MediaSessionSelectionService(catalog,processResolver:resolver);
        IMediaSourceProvider[] providers=[new AimpMediaProvider(lyrics)];
        using var service=new MediaSessionService(catalog,selection,new MediaSnapshotBuilder(lyrics),providers,
            new MediaSourceActivationService(resolver));
        var experiment=new AimpAb(args,service);
        await experiment.Execute();
    }
}
