param([Parameter(Mandatory)][string]$Evidence,[Parameter(Mandatory)][string]$EndpointEvidence)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
   $env:GITHUB_REF -cne 'refs/heads/qa/musicplayer2-native-v142-20261209' -or
   ![Environment]::UserInteractive -or (Get-Process -Id $PID).SessionId -eq 0){throw 'Disposable interactive cloud only.'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
foreach($arg in @($Evidence,$EndpointEvidence)){
    if(![IO.Path]::GetFullPath($arg).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Evidence outside the test runner temp root.'}
}
$work=Join-Path $root 'musicplayer2-release-proof'
$null=New-Item -ItemType Directory -Path $work,$Evidence -Force
$fixtureRoot=Join-Path $root 'melos-real-audio-work/wav'
$endpointFile=Join-Path $EndpointEvidence 'verified-render.json'
$endpoint=if(Test-Path -LiteralPath $endpointFile){Get-Content -LiteralPath $endpointFile -Raw | ConvertFrom-Json}else{$null}
$shaPlayer='195FA94C281F95B50658875F604E23852ED7559BAE966FB9136DF7F5226DF839'
$shaMelos='61088A49A1DBB9D8907CC0CCF94961FA50F4C0C0455996EFD6DC8A6BCC9A20B2'
$alpha='MelosQA-Tone-Alpha';$beta='MelosQA-Tone-Beta'
$paths=@((Join-Path $fixtureRoot "$alpha.wav"),(Join-Path $fixtureRoot "$beta.wav"))
$script:owned=[Collections.Generic.List[Diagnostics.Process]]::new()
$script:rules=[Collections.Generic.List[string]]::new()
$script:mp=$null;$script:mpExe=$null;$script:probe=$null;$script:melos=$null
$summary=[ordered]@{
    os=(Get-CimInstance Win32_OperatingSystem).Caption;build=[Environment]::OSVersion.Version.ToString()
    architecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    session=(Get-Process -Id $PID).SessionId;product='Melos V1.4.2 official portable / MusicPlayer2 V2.78 upstream portable'
    endpoint=$endpoint;player=$null;melos=$null;sourceLaunch=$null;sourcePositive=$null
    nativeQueue='blocked';nativePause='blocked';steps=@();favorite=$null;blocker=$null
}
function Note([string]$s){Write-Host $s;Add-Content -LiteralPath (Join-Path $Evidence 'observations.txt') -Encoding utf8 -Value $s}
function Log([string]$name,$v){Note ($name+' '+($v|ConvertTo-Json -Depth 10 -Compress))}
function BlockNetwork([string]$exe){
    if(![IO.Path]::GetFullPath($exe).StartsWith($work+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Expected exact owned app path.'}
    $rule='Melos MusicPlayer2 local-only QA '+[Guid]::NewGuid().ToString('N')
    $null=New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program $exe -Profile Any -Action Block
    $script:rules.Add($rule)
}
function DownloadZip([string]$origin,[string]$path,[long]$size,[string]$hash){
    $allowed=@('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
    $handler=[Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect=$false
    $client=[Net.Http.HttpClient]::new($handler)
    $client.Timeout=[TimeSpan]::FromSeconds(65)
    $client.DefaultRequestHeaders.UserAgent.ParseAdd('MelosQA-real-local-player')
    try{
        $uri=[uri]$origin
        for($i=0;$i -lt 5;$i++){
            if($uri.Scheme -ne 'https' -or $uri.DnsSafeHost -notin $allowed -or !$uri.IsDefaultPort -or $uri.UserInfo){throw 'Refused nonofficial asset host.'}
            $r=$client.GetAsync($uri,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
            try{
                if([int]$r.StatusCode -in 301,302,303,307,308){
                    if(!$r.Headers.Location){throw 'Redirect without a verified official destination.'}
                    $uri=[uri]::new($uri,$r.Headers.Location);continue
                }
                if([int]$r.StatusCode -ne 200){throw ('Official release asset HTTP '+[int]$r.StatusCode+'.')}
                if($null -ne $r.Content.Headers.ContentLength -and $r.Content.Headers.ContentLength -ne $size){throw 'Official release size differs from its pinned metadata.'}
                $in=$r.Content.ReadAsStream()
                $out=[IO.File]::Create($path)
                try{$in.CopyTo($out)}finally{$out.Dispose();$in.Dispose()}
                if((Get-Item -LiteralPath $path).Length -ne $size -or
                    (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -cne $hash){throw 'Official release digest mismatch; refused before extraction.'}
                return $uri.DnsSafeHost
            }finally{$r.Dispose()}
        }
        throw 'Too many official redirects.'
    }finally{$client.Dispose()}
}
function UniqueExe([string]$dir,[string]$name){
    $p=@(Get-ChildItem -LiteralPath $dir -Filter $name -File -Recurse)
    if($p.Count -ne 1){throw "Expected one official original runtime $name."}
    return $p[0]
}
function Proc([IO.FileInfo]$exe,[string]$arguments){
    $proc=Start-Process -FilePath $exe.FullName -WorkingDirectory $exe.DirectoryName -ArgumentList $arguments -PassThru
    $script:owned.Add($proc)
    return $proc
}
function Quote([string]$s){return '"'+$s.Replace('"','\"')+'"'}
function ReadNative([string]$command='state'){
    $lines=@(& dotnet $script:probe "$($script:mp.Id)" $script:mpExe.FullName $command)
    if($LASTEXITCODE){throw 'Native clock helper rejected the disposable original executable/owner.'}
    return (($lines -join [Environment]::NewLine)|ConvertFrom-Json)
}
function Observe([string]$song,[bool]$playing,[string]$label){
    $flag=if($playing){'Playing'}else{'Paused'}
    $deadline=[DateTime]::UtcNow.AddSeconds(8)
    $first=$null
    do{
        $q=ReadNative
        if($q.sample -and $q.sample.Song -ceq $song -and $q.sample.State -ceq $flag) {$first=$q.sample;break}
        Start-Sleep -Milliseconds 170
    }while([DateTime]::UtcNow -lt $deadline)
    Start-Sleep -Milliseconds 1750
    $second=(ReadNative).sample
    $ok=$false;$delta=$null
    if($first -and $second){
        $delta=[math]::Round($second.RawPosition-$first.RawPosition,3)
        $left=$first.Song -ceq $song -and $first.State -ceq $flag -and $first.Duration -ge 109 -and $first.Duration -le 111
        $right=$second.Song -ceq $song -and $second.State -ceq $flag -and $second.Duration -ge 109 -and $second.Duration -le 111
        $moves=if($playing){$delta -ge 0.70 -and $delta -le 7.0}else{[math]::Abs($delta) -lt 0.12}
        $ok=$left -and $right -and $moves
    }
    $v=[ordered]@{label=$label;target=$song;state=$flag;first=$first;second=$second;deltaSeconds=$delta;nativeClockProof=$ok}
    Log 'INDEPENDENT_WINDOWS_MUSICPLAYER2' $v
    return $v
}

Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class OwnedPlayerPointer {
    [StructLayout(LayoutKind.Sequential)] public struct Point {public int X,Y;}
    [DllImport("user32.dll")] static extern IntPtr WindowFromPhysicalPoint(Point p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h,uint flag);
    [DllImport("user32.dll")] static extern bool SetPhysicalCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern bool GetPhysicalCursorPos(out Point p);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,int x,int y,uint data,UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h,int command);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,System.Text.StringBuilder s,int count);
    public static bool MinimizeOnlyOriginalPlayer(IntPtr h,int owner) {
        var name=new System.Text.StringBuilder(96);
        if(h==IntPtr.Zero||GetWindowThreadProcessId(h,out var id)==0||id!=(uint)owner||
            GetClassName(h,name,name.Capacity)==0||name.ToString()!="MusicPlayer_l3gwYT")return false;
        ShowWindow(h,6);
        return IsIconic(h);
    }
    public static string Inspect(int x,int y,int owned,IntPtr root) {
        var p=new Point{X=x,Y=y};var h=WindowFromPhysicalPoint(p);
        uint id=0;if(h!=IntPtr.Zero)GetWindowThreadProcessId(h,out id);
        return string.Format("point={0},{1}; ownedPID={2}; ownedHWND={3}; active={4}",
            x,y,id==(uint)owned,Same(p,owned,root),GetForegroundWindow()==root);
    }
    static bool Same(Point p,int pid,IntPtr root){
        var h=WindowFromPhysicalPoint(p);
        if(h==IntPtr.Zero||GetWindowThreadProcessId(h,out var actual)==0||actual!=(uint)pid)return false;
        return h==root||GetAncestor(h,2)==root;
    }
    public static bool Click(int x,int y,int owned,IntPtr root) {
        var p=new Point{X=x,Y=y};
        if(root==IntPtr.Zero || !Same(p,owned,root) || !SetPhysicalCursorPos(x,y) ||
            !GetPhysicalCursorPos(out var actual) || actual.X!=x || actual.Y!=y || !Same(actual,owned,root))return false;
        mouse_event(2,0,0,0,UIntPtr.Zero);
        mouse_event(4,0,0,0,UIntPtr.Zero);
        return true;
    }
}
'@
$uia=[Windows.Automation.AutomationElement]
function OwnWindows([int]$owner){
    $condition=[Windows.Automation.PropertyCondition]::new($uia::ProcessIdProperty,$owner)
    $uia::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$condition)
}
function OnCard($window,$property,[string]$value){
    $q=[Windows.Automation.PropertyCondition]::new($property,$value)
    @($window.FindAll([Windows.Automation.TreeScope]::Descendants,$q) | Where-Object {
        $_.Current.ProcessId -eq $window.Current.ProcessId -and !$_.Current.IsOffscreen
    })
}
function FindCard([int]$owner,[string]$song,[int]$seconds=9){
    $end=[DateTime]::UtcNow.AddSeconds($seconds)
    do{
        foreach($wa in @(OwnWindows $owner)){
            try{
                if($wa.Current.Name -notmatch '(?i)Melos.*(Music Card|音乐卡片|音樂卡片)'){continue}
                $title=@(OnCard $wa $uia::NameProperty $song) + @(OnCard $wa $uia::NameProperty ($song+'.wav'))
                if($title.Count){return $wa}
            }catch [Windows.Automation.ElementNotAvailableException]{}
        }
        Start-Sleep -Milliseconds 195
    }while([DateTime]::UtcNow -lt $end)
    return $null
}
function ClickCard($card,[int]$owner,[string[]]$ids){
    $hwnd=[IntPtr]$card.Current.NativeWindowHandle
    if($hwnd -ne [IntPtr]::Zero){[void][OwnedPlayerPointer]::SetForegroundWindow($hwnd)}
    Start-Sleep -Milliseconds 130
    foreach($id in $ids){
        foreach($choice in @(OnCard $card $uia::AutomationIdProperty $id)){
            $bounds=$choice.Current.BoundingRectangle
            if(!$choice.Current.IsEnabled -or $bounds.IsEmpty -or $bounds.Width -lt 4 -or $bounds.Height -lt 4){continue}
            foreach($offset in @(0.5,0.42,0.58)){
                $x=[int]($bounds.Left+$bounds.Width*$offset);$y=[int]($bounds.Top+$bounds.Height/2)
                if([OwnedPlayerPointer]::Click($x,$y,$owner,$hwnd)){
                    Note "Original Melos visible native pointer click '$id' under exact owned HWND/PID."
                    return @{id=$id;input='physical-screen Windows pointer'}
                }
                Note ('HIT_REFUSED '+$id+' '+[OwnedPlayerPointer]::Inspect($x,$y,$owner,$hwnd))
            }
            # This is the visible/enabled production WPF button's documented accessibility action,
            # not a direct player command, simulated event, callback or invocation of Melos internals.
            $inv=$null
            if($hwnd -ne [IntPtr]::Zero -and $choice.Current.ProcessId -eq $owner -and
                $choice.Current.IsEnabled -and !$choice.Current.IsOffscreen -and
                $choice.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$inv)){
                $inv.Invoke()
                Note "Original owned visible Melos accessibility activation '$id' (UIA Invoke, not physical pointer)."
                return @{id=$id;input='native accessibility activation on actual visible WPF button'}
            }
        }
    }
    return $null
}
function OriginalFavoriteRead([string]$active,[string]$internalFixture,$win){
    $file=Join-Path $script:mpExe.DirectoryName 'playlist/favourite.playlist'
    if(![IO.Path]::GetFullPath($file).StartsWith($work+'\',[StringComparison]::OrdinalIgnoreCase) -or !$win){
        return @{status='blocked';why='No isolated local favorite file scope and actual card.'}
    }
    if(!(Test-Path -LiteralPath $file -PathType Leaf)){
        return @{status='blocked';why='The upstream app did not create the isolated portable favorites file. No disk or favorite writes.'}
    }
    $before=(Get-FileHash -LiteralPath $file).Hash
    $lines=@(Get-Content -LiteralPath $file)
    $found=@($lines|Where-Object { $_ -and $_.IndexOf($internalFixture,[StringComparison]::OrdinalIgnoreCase) -ge 0 })
    $nonFixture=@($lines|Where-Object {
        $_ -match '(?i)\.(wav|flac|mp3|ogg|aac|m4a)' -and ($_.IndexOf($internalFixture,[StringComparison]::OrdinalIgnoreCase) -lt 0)
    })
    $heart=$null
    foreach($id in @('FavoriteButton','WideFavoriteButton','SquareFavoriteButton','BarFavoriteButton')){
        $heart=OnCard $win $uia::AutomationIdProperty $id | Select-Object -First 1
        if($heart){break}
    }
    $label=if($heart){$heart.Current.Name}else{$null}
    $same=$before -ceq (Get-FileHash -LiteralPath $file).Hash
    $hasOnlySample=$found.Count -eq 1 -and $nonFixture.Count -eq 0
    $liked=$label -match '^(Remove from|取消喜欢|取消喜歡)'
    if($hasOnlySample -and $same -and $liked){
        return @{status='pass';fixture=$active;why='Existing local-only favorite independently persisted and read in Melos. No click/write.';label=$label}
    }
    return @{status='blocked';fixture=$active;why='No exact existing local-only confirmed favorite to read, or no corresponding liked indicator; no click/write.';entryCount=$found.Count;unchanged=$same;label=$label}
}

try {
    if(!$endpoint -or !$endpoint.ready -or (!$endpoint.clock -and !$endpoint.pcm)){
        throw 'No independent audio output or real Windows render clock established on this disposable machine.'
    }
    Note "Independent Windows output prepared: stock-or-vendor as in receipt; virtual endpoint if installed; clock=$($endpoint.clock), PCM=$($endpoint.pcm). No physical-speaker claim."
    foreach($p in $paths){
        if(!(Test-Path -LiteralPath $p -PathType Leaf)){throw 'Known local WAV fixture missing.'}
    }
    if(Get-Process -Name MusicPlayer2,AFMediaBar -ErrorAction SilentlyContinue){throw 'Preexisting product process on purported fresh VM.'}
    $mpZip=Join-Path $work 'MusicPlayer2-official.zip'; $melosZip=Join-Path $work 'Melos-official.zip'
    $p1='https://github.com/zhongyang219/MusicPlayer2/releases/download/V2.78/MusicPlayer2_V2.78_x64.zip'
    $p2='https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip'
    $mpHost=DownloadZip $p1 $mpZip 6393810 $shaPlayer
    $melosHost=DownloadZip $p2 $melosZip 149991708 $shaMelos
    $d1=Join-Path $work 'official-player';$d2=Join-Path $work 'official-melos'
    Expand-Archive -LiteralPath $mpZip -DestinationPath $d1
    Expand-Archive -LiteralPath $melosZip -DestinationPath $d2
    $script:mpExe=UniqueExe $d1 'MusicPlayer2.exe'
    $melosExe=UniqueExe $d2 'AFMediaBar.exe'
    $summary.player=@{pin=$shaPlayer;host=$mpHost;version=$script:mpExe.VersionInfo.FileVersion;source=$p1;package='official upstream x64 ZIP; digest, not Authenticode signature'}
    $summary.melos=@{pin=$shaMelos;host=$melosHost;version=$melosExe.VersionInfo.ProductVersion;source=$p2;package='unmodified public x64 portable ZIP'}
    Log 'EXACT_PLAYER' $summary.player; Log 'EXACT_MELOS' $summary.melos
    if($script:mpExe.VersionInfo.FileVersion -notmatch '^2\.7\.8\.0$' -or $melosExe.VersionInfo.ProductVersion -notmatch '(?i)^v?1\.4\.2(?:\.0)?$'){
        throw 'Archive contained unexpected version metadata.'
    }
    BlockNetwork $script:mpExe.FullName;BlockNetwork $melosExe.FullName
    $portable=Join-Path $script:mpExe.DirectoryName 'global_cfg.ini'
    if(Test-Path -LiteralPath $portable){throw 'An unexpected config was already shipped; do not overwrite it.'}
    @('[config]','portable_mode=1') | Set-Content -LiteralPath $portable -Encoding ascii
    # Leave engine/SMTC prefs stock, do not use legacy SDL dummy/FFmpeg override.
    if($env:SDL_AUDIODRIVER -eq 'dummy'){throw 'Unexpected dummy audio configuration; refusing benchmark.'}
    $probeBin=Join-Path $work 'clock-witness'
    dotnet build (Join-Path $PSScriptRoot 'Clock/Clock.csproj') -c Release -o $probeBin
    if($LASTEXITCODE){throw 'Independent Windows clock probe did not build.'}
    $script:probe=Join-Path $probeBin 'MelosQaNativeMusicPlayer2Clock.dll'
    $script:mp=Proc $script:mpExe (($paths|ForEach-Object {Quote $_}) -join ' ')
    $summary.sourceLaunch=@{type='normal executable open with two original local WAV path arguments';pid=$script:mp.Id}
    $wait=[DateTime]::UtcNow.AddSeconds(15)
    $u=$null
    do {
        $script:mp.Refresh()
        if($script:mp.HasExited){throw 'Official stock MusicPlayer2 process exited.'}
        $u=(ReadNative).sample
        if($u){break}
        Start-Sleep -Milliseconds 250
    }while([DateTime]::UtcNow -lt $wait)
    $summary.sourceLaunch.native=$u
    Log 'NATIVE_OPEN' $summary.sourceLaunch
    if(!$u){throw 'No unique exact MusicPlayer2.exe SMTC session for either known local WAV; no conclusion about Melos.'}
    if($u.State -ne 'Playing'){
        Log 'NATIVE_PLAY_STAGING' (ReadNative 'play')
    }
    $summary.sourcePositive=Observe $u.Song $true 'MusicPlayer2 original playback before Melos'
    if(!$summary.sourcePositive.nativeClockProof){
        throw 'MusicPlayer2 itself did not prove advancing native clock and duration on the local WAV before Melos; no transport read.'
    }
    Note 'NATIVE_PLAYER_CLOCK_PASS before launching Melos.'
    $maybeCore=try{@((Get-Process -Id $script:mp.Id).Modules|Where-Object {$_.ModuleName -match '^(?i)bass\.dll|^avcodec|^SDL'}|ForEach-Object {$_.ModuleName}|Select-Object -Unique)}catch{@('not observable')}
    Log 'NATIVE_MODULES' @{observed=$maybeCore;engineOverrides=$false}

    $first=$u.Song
    $other=if($first -ceq $alpha){$beta}else{$alpha}
    $canPair=$false
    if($summary.sourcePositive.second.CanNext){
        Log 'NATIVE_NEXT_STAGING' (ReadNative 'next')
        $next=Observe $other $true 'MusicPlayer2 original native Next before Melos'
        if($next.nativeClockProof -and $next.second.CanPrevious){
            Log 'NATIVE_PREVIOUS_STAGING' (ReadNative 'previous')
            $previous=Observe $first $true 'MusicPlayer2 original native Previous before Melos'
            $canPair=$previous.nativeClockProof
        }
    }
    $summary.nativeQueue=if($canPair){'pass'}else{'blocked, no confirmed ordered two-track Next and Previous before Melos'}
    $actual=(ReadNative).sample
    if(!$actual -or $actual.State -ne 'Playing'){throw 'No eligible current independent native playing title after queue check.'}
    if(!$canPair){$first=$actual.Song}
    if($actual.Song -cne $first){throw 'Native queue did not return to the known opening track.'}
    Log 'NATIVE_PAUSE_STAGING' (ReadNative 'pause')
    $paused=Observe $first $false 'MusicPlayer2 original native pause to establish pre-Melos state'
    if(!$paused.nativeClockProof){throw 'Could not independently stage the real native paused state; no Melos Play inferred.'}
    $summary.nativePause='pass'
    # Do not let the known original upstream playback window occlude the desktop card when it is tested.
    $minimized=$false
    foreach($knownPlayer in @(OwnWindows $script:mp.Id)){
        if([OwnedPlayerPointer]::MinimizeOnlyOriginalPlayer([IntPtr]$knownPlayer.Current.NativeWindowHandle,$script:mp.Id)){
            $minimized=$true;break
        }
    }
    Log 'SCOPE_NATIVE_FOREGROUND' @{playerMainMinimized=$minimized;cardPinnedForIsolatedDisplay=$true;playbackProcessStillRunning=(!$script:mp.HasExited)}
    $profile=Join-Path $work 'melos-local-profile';$null=New-Item -ItemType Directory -Path $profile
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"desktopCard":{"isOpen":true,"lyricsVisible":false,"topmost":true,"left":40,"top":40}}}' |
        Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
    $prior=$env:AFMEDIABAR_DATA_DIR
    try{
        $env:AFMEDIABAR_DATA_DIR=$profile
        $script:melos=Proc $melosExe '--startup'
    }finally{$env:AFMEDIABAR_DATA_DIR=$prior}
    $plans=@(
        @{ name='play';from=$first;before='Paused';to=$first;playing=$true;ids=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton') },
        @{ name='pause';from=$first;before='Playing';to=$first;playing=$false;ids=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton') },
        @{ name='resume';from=$first;before='Paused';to=$first;playing=$true;ids=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton') }
    )
    if($canPair){
        $plans+=@(
          @{name='next';from=$first;before='Playing';to=$other;playing=$true;ids=@('NextButton','WideNextButton','SquareNextButton','BarNextButton')},
          @{name='previous';from=$other;before='Playing';to=$first;playing=$true;ids=@('PreviousButton','PrevButton','WidePrevButton','SquarePrevButton','BarPrevButton')}
        )
    }else{
        $summary.steps+=@(@{name='next';status='blocked';why='Native ordered two-track precondition unverified.'},@{name='previous';status='blocked';why='Native ordered two-track precondition unverified.'})
    }
    $chainReady=$true
    foreach($plan in $plans){
        if(!$chainReady){
            $nextBlocked=@{name=$plan.name;status='blocked';why='The prior ordered transport step did not qualify.'}; $summary.steps+=@($nextBlocked); Log 'PLAYBACK_STEP' $nextBlocked; continue
        }
        $native=(ReadNative).sample;$card=FindCard $script:melos.Id $plan.from
        if(!$native -or $native.Song -cne $plan.from -or $native.State -cne $plan.before -or !$card){
            $entry=@{name=$plan.name;status='blocked';why='No same current title/state in independent Windows readback and visible exact official Melos card before click.'}
        }else{
            $pressed=ClickCard $card $script:melos.Id $plan.ids
            if(!$pressed){
                $entry=@{name=$plan.name;status='blocked';why='No physical hit or verified accessibility action on a visible/enabled owned real card control.'}
            }else{
                $r=Observe $plan.to $plan.playing ('original official Melos '+$plan.name)
                $final=FindCard $script:melos.Id $plan.to 5
                $entry=@{name=$plan.name;status=$(if($r.nativeClockProof -and $final){'pass'}else{'fail'});nativeButton=$pressed.id;input=$pressed.input;clock=$r;actualCardTitleReadBack=[bool]$final}
            }
        }
        $summary.steps+=@($entry)
        Log 'PLAYBACK_STEP' $entry
        $chainReady=$entry.status -ceq 'pass'
    }
    if($script:melos -and $script:mp){
        $state=(ReadNative).sample
        if($state){
            $targetFile=Join-Path $fixtureRoot ($state.Song+'.wav')
            $summary.favorite=OriginalFavoriteRead $state.Song $targetFile (FindCard $script:melos.Id $state.Song 4)
            Log 'FAVORITE_LOCAL_READ_ONLY' $summary.favorite
        }
    }
} catch {
    $summary.blocker=$_.Exception.Message
    Note ('QA_BLOCKED '+$summary.blocker)
} finally {
    foreach($name in @('play','pause','resume','next','previous')){
        if(!@($summary.steps|Where-Object {$_.name -ceq $name}).Count){
            $summary.steps+=@(@{name=$name;status='blocked';why=$(if($summary.blocker){$summary.blocker}else{'Action precondition not verified.'})})
        }
    }
    if(!$summary.favorite){$summary.favorite=@{status='blocked';why='Independent original player/card readout did not proceed; no favorite writes.'}}
    $summary | ConvertTo-Json -Depth 13 | Set-Content -LiteralPath (Join-Path $Evidence 'musicplayer2-proof.json') -Encoding utf8
    Log 'RESULT' $summary
    foreach($c in $script:owned){try{if(!$c.HasExited){$null=$c.CloseMainWindow();if(!$c.WaitForExit(1500)){$c.Kill($true)}}}catch{}}
    foreach($rule in $script:rules){try {Remove-NetFirewallRule -DisplayName $rule -ErrorAction Stop}catch {}}
}
if($summary.blocker -or @($summary.steps|Where-Object {$_.status -ne 'pass'}).Count){throw 'One or more transport steps did not qualify. See explicit scoped result artifact; no inferred compatibility.'}
