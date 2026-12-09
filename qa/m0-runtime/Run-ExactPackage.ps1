[CmdletBinding()]
param([switch]$SettingsOnly,[switch]$PortableOnly)
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$PSNativeCommandUseErrorActionPreference=$false
Set-StrictMode -Version Latest
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -cne 'Yourkaikai/Melos' -or $env:RUNNER_OS -ne 'Windows' -or
    !$env:GITHUB_REF.StartsWith('refs/heads/qa/') -or ![Environment]::UserInteractive -or
    (Get-Process -Id $PID).SessionId -eq 0) { throw 'Interactive Yourkaikai/Melos disposable hosted Windows QA only.' }
if($PortableOnly -and (!$SettingsOnly -or $env:GITHUB_REF -cne 'refs/heads/qa/m0-settings-quick-20261209')){throw 'Portable-only reproduction is never whole-package acceptance and is restricted to the named short QA branch.'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
function InGuestTemp([string]$p) {
    if (!$p -or ![IO.Path]::GetFullPath($p).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) {
        throw 'All inputs and evidence must live only in the disposable job temp.'
    }
    return [IO.Path]::GetFullPath($p)
}
$Evidence=InGuestTemp $env:MELOS_M0_ACCEPT_EVIDENCE
$work=Join-Path $root ('frozen-m0-runtime-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory $work,$Evidence -Force
$script:children=[Collections.Generic.List[Diagnostics.Process]]::new()
$script:firewalls=[Collections.Generic.List[string]]::new()
$script:stats=[Collections.Generic.List[object]]::new()
$profile=Join-Path $work 'chrome-profile'
$fixture=Join-Path $work 'local-fixture'
$sourceTree='c651bf332c6caf27c072a2297b4c29c8fcbf52e6'
$sourceHead='2bee64e9292fae126e0264435edc2d659f71b4d9'
$summary=[ordered]@{ source=$null; verifiedPackage=$null; operatingSystem=$null; video=$null; chrome=$null;
    mode=$(if($SettingsOnly){'settings-only'}else{'complete'}); direct=$null; steps=@(); cases=[ordered]@{}; stoppedAt=$null; startedUtc=[DateTimeOffset]::UtcNow.ToString('o'); completedUtc=$null }
function Say([string]$line) { Write-Host $line; Add-Content -LiteralPath (Join-Path $Evidence 'native-chrome.txt') -Value $line }
function Quote([string]$value) { '"'+$value+'"' }
function CheckHash([string]$file,[string]$want) {
    $hash=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if ($hash -ine $want) { throw "Digest mismatch for $([IO.Path]::GetFileName($file)): actual $hash" }
    Say "Pinned SHA-256 verified: $hash"
    return $hash
}
function Sign([string]$file) {
    $signature=Get-AuthenticodeSignature -LiteralPath $file
    $publisher=if($signature.SignerCertificate) { $signature.SignerCertificate.Subject } else { $null }
    Say "Authenticode $([IO.Path]::GetFileName($file)): $($signature.Status); subject=$publisher"
    return @{ status=[string]$signature.Status; publisher=$publisher }
}
function StartOwned([string]$exe,[string]$arg='') {
    $start=@{ FilePath=$exe; WorkingDirectory=(Split-Path -Parent $exe); PassThru=$true }
    if ($arg) { $start.ArgumentList=$arg }
    $child=Start-Process @start
    $script:children.Add($child)
    return $child
}
function OwnWindows([int]$ownId) {
    $ae=[Windows.Automation.AutomationElement]
    $own=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,$ownId)
    $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$own)
}
function FindUia($window,$property,$value) {
    $cond=[Windows.Automation.PropertyCondition]::new($property,$value)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$cond)
}
function BlockExternal([string]$file) {
    $rule='Melos frozen M0 runtime test '+[guid]::NewGuid().ToString('N')
    $null=New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program $file -Profile Any -Action Block
    $script:firewalls.Add($rule)
}
function ExploreExe([string]$target,[string[]]$names) {
    $all=@(Get-ChildItem -LiteralPath $target -Recurse -File | Where-Object {$_.Name -in $names} | Sort-Object FullName)
    if($all.Count -lt 1){throw ('Verified official package did not produce app '+($names -join ', '))}
    return $all[0].FullName
}

Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class MelosOwnedMouse {
    [StructLayout(LayoutKind.Sequential)] public struct P {public int X,Y;}
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(P p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags,int x,int y,uint data,UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    public static bool Owns(IntPtr h,int owner){ return h!=IntPtr.Zero && GetWindowThreadProcessId(h,out var p)!=0 && p==(uint)owner; }
    public static bool HitOwner(int x,int y,int owner){ return Owns(WindowFromPoint(new P{X=x,Y=y}),owner); }

    public static bool Click(int x,int y,int owned) {
        var point=new P{X=x,Y=y};
        if(WindowFromPoint(point)==IntPtr.Zero) return false;
        GetWindowThreadProcessId(WindowFromPoint(point),out var pid);
        if(pid!=(uint)owned || !SetCursorPos(x,y)) return false;
        GetWindowThreadProcessId(WindowFromPoint(point),out pid);
        if(pid!=(uint)owned) return false;
        mouse_event(2,0,0,0,UIntPtr.Zero);
        mouse_event(4,0,0,0,UIntPtr.Zero);
        return true;
    }
}
'@
function GetBrowser([string]$mode='state',[string]$browserProfile=$profile,[string]$browserUri=$script:uri) {
    $raw = & node (Join-Path $PSScriptRoot 'chrome-local.mjs') $browserProfile $browserUri $mode
    if($LASTEXITCODE){throw 'Owned Chrome fixture readback failed.'}
    return ($raw|ConvertFrom-Json)
}
function WaitChrome([string]$song,[bool]$paused,[string]$kind='',[int]$afterCount=0) {
    $until=[DateTime]::UtcNow.AddSeconds(7)
    do {
        $s=GetBrowser
        if($s.title -ceq $song -and $s.paused -eq $paused -and $s.ready -ge 2 -and !$s.error -and
            (!$kind -or ($s.lastAction -ceq $kind -and $s.eventCount -gt $afterCount))) {return $s}
        Start-Sleep -Milliseconds 260
    } while([DateTime]::UtcNow -lt $until)
    throw ('Expected actual Chrome state not observed: '+($s|ConvertTo-Json -Compress))
}
function Pair([string]$song,[bool]$paused,[string]$kind='',[int]$afterCount=0) {
    $s=WaitChrome $song $paused $kind $afterCount
    Start-Sleep -Milliseconds 1050
    $final=GetBrowser
    $delta=[Math]::Round($final.time-$s.time,3)
    if($final.title -cne $song -or $final.paused -ne $paused -or $final.error -or
        ($paused -and [Math]::Abs($delta) -gt .06) -or (!$paused -and $delta -lt .65)) {
        throw ('The readback did not hold normal progress or pause: '+(@{before=$s;after=$final;delta=$delta}|ConvertTo-Json -Compress))
    }
    return @{before=$s;after=$final;delta=$delta;paused=$paused;action=$kind}
}
function FindCard([int]$owner,[string]$song) {
    $until=[DateTime]::UtcNow.AddSeconds(14)
    do {
        foreach($win in @(OwnWindows $owner)) {
            $title=FindUia $win ([Windows.Automation.AutomationElement]::NameProperty) $song
            if($title -and !$title.Current.IsOffscreen -and $title.Current.ProcessId -eq $owner){return $win}
        }
        Start-Sleep -Milliseconds 250
    } while([DateTime]::UtcNow -lt $until)
    throw "Exact owned frozen candidate desktop card title not visible: $song"
}
function ClickCard($window,[int]$owner,[string[]]$ids) {
    $rootHwnd=[IntPtr]$window.Current.NativeWindowHandle
    if($rootHwnd -ne [IntPtr]::Zero){$null=[MelosOwnedMouse]::SetForegroundWindow($rootHwnd)}
    foreach($id in $ids){
        $control=FindUia $window ([Windows.Automation.AutomationElement]::AutomationIdProperty) $id
        if(!$control -or $control.Current.IsOffscreen -or !$control.Current.IsEnabled -or $control.Current.ProcessId -ne $owner) {continue}
        $box=$control.Current.BoundingRectangle
        if ($box.IsEmpty -or $box.Width -lt 4 -or $box.Height -lt 4) {continue}
        if([MelosOwnedMouse]::Click([int]($box.Left+$box.Width/2),[int]($box.Top+$box.Height/2),$owner)) {
            Say "NATIVE_POINTER $id PID=$owner"
            return $id
        }
    }
    throw ('No exact owned visible/enabled original control could receive a real pointer click: '+($ids -join ', '))
}
function Stat([Diagnostics.Process]$p,[string]$stage) {
    $p.Refresh()
    if($p.HasExited){throw 'Melos exited, no memory/CPU result possible'}
    $s=[ordered]@{ stage=$stage; utc=[DateTimeOffset]::UtcNow.ToString('o'); pid=$p.Id; wallSec=[Math]::Round($watch.Elapsed.TotalSeconds,2);
        oneCoreCPUSeconds=[Math]::Round($p.TotalProcessorTime.TotalSeconds,3);
        threads=$p.Threads.Count; privateMiB=[math]::Round($p.PrivateMemorySize64/1mb,1); rssMiB=[math]::Round($p.WorkingSet64/1mb,1) }
    $script:stats.Add($s)
    if($stage -ne 'soak-sample'){Say ('MEM '+($s|ConvertTo-Json -Compress))}
}

. (Join-Path $PSScriptRoot 'NativeUx.ps1')
function InvokeCase([string]$name,[scriptblock]$body) {
    try {
        $data=& $body
        $summary.cases[$name]=[ordered]@{ result='pass'; details=$data }
        Say "PASS $name"
    } catch {
        $summary.cases[$name]=[ordered]@{ result='not-verified'; why=$_.Exception.Message; witnessLine=$_.InvocationInfo.ScriptLineNumber }
        Say ('NOT-VERIFIED '+$name+' witness line '+$_.InvocationInfo.ScriptLineNumber+': '+$_.Exception.Message)
    }
}
function BrowserSettled([bool]$paused,[string]$song) {
    $x=GetBrowser
    Start-Sleep -Milliseconds 900
    $y=GetBrowser
    $delta=$y.time-$x.time
    if($delta -lt -50 -and !$paused){$delta+=110}
    if($x.paused -ne $paused -or $y.paused -ne $paused -or $x.title -cne $song -or
       $y.title -cne $song -or $x.error -or $y.error -or
       ($paused -and [Math]::Abs($delta) -gt .06) -or (!$paused -and $delta -lt .55)){
        throw ('Independent Chrome source was not stable during resource observation '+(@{before=$x;after=$y;delta=$delta}|ConvertTo-Json -Compress))
    }
    return @{actualSeconds=[Math]::Round($delta,3); expectedPaused=$paused; title=$song}
}
function CurrentCard([int]$owner) {
    foreach($win in @(OwnWindows $owner)){
        foreach($id in @('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')){
            try{
                $x=FindUia $win ([Windows.Automation.AutomationElement]::AutomationIdProperty) $id
                if(!$win.Current.IsOffscreen -and $x -and !$x.Current.IsOffscreen){return $win}
            }catch [Windows.Automation.ElementNotAvailableException]{}
        }
    }
    return $null
}
function SamplePhase([Diagnostics.Process]$finger,[string]$name,[int]$minutes,[bool]$expectedVisible,[bool]$paused,[string]$song) {
    $phase=[Diagnostics.Stopwatch]::StartNew()
    $start=$script:stats.Count
    for($n=0;$n -le $minutes;$n++) {
        $wait=[int](1000*(60*$n-$phase.Elapsed.TotalSeconds))
        if($wait -gt 0){Start-Sleep -Milliseconds $wait}
        $client=BrowserSettled $paused $song
        $card=CurrentCard $finger.Id
        $show=$null -ne $card
        Stat $finger $name
        $sample=$script:stats[$script:stats.Count-1]
        $sample['phaseElapsedSec']=[Math]::Round($phase.Elapsed.TotalSeconds,3)
        $sample['cardVisible']=$show
        $sample['sourcePaused']=$paused
        $sample['sourceClockDeltaSec']=$client.actualSeconds
        $sample['title']=$song
        $sample['cardMatched']=$false
        if($show){
            $title=FindUia $card ([Windows.Automation.AutomationElement]::NameProperty) $song
            $sample['cardMatched']=$null -ne $title -and !$title.Current.IsOffscreen
        }
        if($show -ne $expectedVisible){throw "$name minute $n, expected card visibility $expectedVisible, observed $show"}
        Say ('SAMPLE '+($sample|ConvertTo-Json -Compress))
        ($sample|ConvertTo-Json -Compress) | Add-Content -LiteralPath (Join-Path $Evidence 'samples.jsonl') -Encoding utf8
    }
    $points=@($script:stats | Select-Object -Skip $start)
    $a=$points[0];$b=$points[-1]
    return [ordered]@{ seconds=[Math]::Round($b.wallSec-$a.wallSec,2); count=$points.Count;
        privateMin=($points.privateMiB|Measure-Object -Minimum).Minimum;
        privateMax=($points.privateMiB|Measure-Object -Maximum).Maximum;
        firstPrivate=$a.privateMiB; lastPrivate=$b.privateMiB;
        threadsMin=($points.threads|Measure-Object -Minimum).Minimum;
        threadsMax=($points.threads|Measure-Object -Maximum).Maximum;
        avgOneCorePct=[Math]::Round(100*($b.oneCoreCPUSeconds-$a.oneCoreCPUSeconds)/($b.wallSec-$a.wallSec),2);
        visible=$expectedVisible; paused=$paused; matchingTitleSamples=@($points|Where-Object cardMatched).Count }
}
try {
    $manifest=Get-Content -LiteralPath (InGuestTemp $env:MELOS_M0_FROZEN_MANIFEST) -Raw | ConvertFrom-Json
    if($manifest.sourceTree -cne $sourceTree -or $manifest.candidateHead -cne $sourceHead){throw 'Build manifest is not the original frozen M0 source/tree.'}
    $keys=@('portableSHA256','publishedExeSHA256');if(!$PortableOnly){$keys+=@('setupSHA256')}
    foreach($key in $keys){
        if($manifest.$key -inotmatch '^[0-9a-f]{64}$'){throw "Missing exact binary identity: $key"}
    }
    $summary.source=@{head=$manifest.candidateHead;tree=$manifest.sourceTree;runId=$env:GITHUB_RUN_ID;qaRef=$env:GITHUB_REF}
    $zip=InGuestTemp $env:MELOS_M0_FROZEN_PORTABLE
    $dist=Join-Path $work 'frozen-portable'
    $setupHash=$null
    if(!$PortableOnly){$setupHash=CheckHash (InGuestTemp $env:MELOS_M0_FROZEN_INSTALLER) $manifest.setupSHA256}
    $zipHash=CheckHash $zip $manifest.portableSHA256
    Expand-Archive -LiteralPath $zip -DestinationPath $dist
    $a=@(Get-ChildItem -LiteralPath $dist -Recurse -File -Filter 'AFMediaBar.exe')
    if($a.Count -ne 1){throw 'Verified portable archive did not contain exactly one expected Melos executable.'}
    $exe=$a[0].FullName
    $exeHash=CheckHash $exe $manifest.publishedExeSHA256
    $summary.verifiedPackage=@{setupSHA256=$setupHash;portableSHA256=$zipHash;exeSHA256=$exeHash;
        peVersion=$a[0].VersionInfo.FileVersion;productVersion=$a[0].VersionInfo.ProductVersion;
        packageKind=$(if($PortableOnly){'independent settings-only same-source portable; no installer tested'}else{'exact portable from same setup/publish candidate'}); appAuthenticode=(Get-AuthenticodeSignature -LiteralPath $exe).Status.ToString()}
    Say ('FROZEN_BYTE_IDENTITY '+($summary.verifiedPackage|ConvertTo-Json -Compress))
    $os=Get-CimInstance Win32_OperatingSystem | Select-Object -First 1
    $summary.operatingSystem=@{name=$os.Caption;version=$os.Version;build=$os.BuildNumber;
      architecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();
      processors=[Environment]::ProcessorCount}
    $summary.video=@(Get-CimInstance Win32_VideoController -ErrorAction SilentlyContinue |
       Select-Object Name,DriverVersion,CurrentHorizontalResolution,CurrentVerticalResolution,CurrentRefreshRate)
    Say ('OS_VIDEO '+(@{os=$summary.operatingSystem;video=$summary.video}|ConvertTo-Json -Depth 5 -Compress))
    if(@(Get-Process AFMediaBar -ErrorAction SilentlyContinue).Count){throw 'Unexpected existing application instance; never interact with another process or profile.'}

    $chromePaths=@((Join-Path $env:ProgramFiles 'Google/Chrome/Application/chrome.exe'))
    $x86=[Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if($x86){$chromePaths+=@(Join-Path $x86 'Google/Chrome/Application/chrome.exe')}
    $browser=$chromePaths|Where-Object {Test-Path -LiteralPath $_ -PathType Leaf}|Select-Object -First 1
    if(!$browser){throw 'Official Chrome binary not available on this runner'}
    $proof=Sign $browser
    if($proof.status -ne 'Valid' -or $proof.publisher -notmatch '(?i)CN=Google LLC(?:,|$)'){throw 'Chrome not launched without valid Google Authenticode.'}
    $summary.chrome=@{version=(Get-Item $browser).VersionInfo.ProductVersion;publisher=$proof.publisher;
      deviceMode='runner stock; standalone browser clock, not PCM/hardware sound or render endpoint validation'}
    Say ('CHROME '+($summary.chrome|ConvertTo-Json -Compress))
    & python (Join-Path $PSScriptRoot 'fixture.py') $fixture
    if($LASTEXITCODE){throw 'Cannot generate the local two-tone fixture'}
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'chrome-fixture.html') (Join-Path $fixture 'player.html')
    $script:uri=[Uri]::new((Join-Path $fixture 'player.html')).AbsoluteUri
    BlockExternal $browser
    $null=StartOwned $browser ('--user-data-dir='+(Quote $profile)+' --no-first-run --no-default-browser-check --disable-extensions --disable-sync --disable-background-networking --remote-debugging-address=127.0.0.1 --remote-debugging-port=0 --window-size=820,620 --window-position=8,8 --new-window '+(Quote $script:uri))
    $alpha='MelosQA-Tone-Alpha';$beta='MelosQA-Tone-Beta'
    $null=GetBrowser start
    $summary.direct=Pair $alpha $false
    Say ('CHROME_DIRECT_CLOCK '+($summary.direct|ConvertTo-Json -Depth 5 -Compress))

    BlockExternal $exe
    $conf=Join-Path $work 'melos-profile'
    $null=New-Item -ItemType Directory $conf -Force
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"launchAtStartup":false,"interfaceLanguage":"English","lyricsEnabled":false,"desktopCard":{"isOpen":true,"lyricsVisible":false,"left":40,"top":40},"update":{"autoCheckEnabled":false,"lastSeenVersion":"1.4.2"}}}' |
        Set-Content -LiteralPath (Join-Path $conf 'settings.json') -Encoding utf8
    $original=$env:AFMEDIABAR_DATA_DIR
    try{$env:AFMEDIABAR_DATA_DIR=$conf;$melos=StartOwned $exe '--startup'}finally{$env:AFMEDIABAR_DATA_DIR=$original}
    $watch=[Diagnostics.Stopwatch]::StartNew()
    if(!$SettingsOnly) {
    InvokeCase 'five-original-card-controls' {
        $null=FindCard $melos.Id $alpha
        Stat $melos 'card-visible-baseline'
        $null=GetBrowser pause
        $null=Pair $alpha $true
        $plans=@(
         @{step='Play'; before=$alpha; after=$alpha; paused=$False; kind='play'; ids=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')},
         @{step='Pause'; before=$alpha; after=$alpha; paused=$True; kind='pause'; ids=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')},
         @{step='Resume'; before=$alpha; after=$alpha; paused=$False; kind='play'; ids=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')},
         @{step='Next'; before=$alpha; after=$beta; paused=$False; kind='nexttrack'; ids=@('NextButton','WideNextButton','SquareNextButton','BarNextButton')},
         @{step='Previous'; before=$beta; after=$alpha; paused=$False; kind='previoustrack'; ids=@('PreviousButton','PrevButton','WidePrevButton','SquarePrevButton','BarPrevButton')}
        )
        foreach($plan in $plans) {
            $current=GetBrowser
            $card=FindCard $melos.Id $plan.before
            $pressed=ClickCard $card $melos.Id $plan.ids
            $observed=Pair $plan.after $plan.paused $plan.kind $current.eventCount
            $summary.steps+=@(@{step=$plan.step;pressed=$pressed;observed=$observed})
            Say ('FROZEN_CONTROL '+($summary.steps[-1]|ConvertTo-Json -Depth 7 -Compress))
            Stat $melos $plan.step
        }
        Say 'CHROME_TRANSPORT_PASS: frozen M0 Melos pointer Play, Pause, Resume, Next, Previous; independent actual HTML audio clock and Chrome action event.'
    
        return @($summary.steps|ForEach-Object { $_.step })
    }
    }

    $cur=GetBrowser
    if($cur.paused){$null=GetBrowser start}
    $song=(GetBrowser).title
    InvokeCase 'native-settings-keys-and-local-lyrics-toggle' { RunSettings $melos $exe $conf }
    if(!$SettingsOnly) {
    InvokeCase 'original-card-lyrics-offline' { RunCardLyrics $melos $song }
    InvokeCase 'real-focus-open-close' { RunFocus $melos $song }
    $null=CheckHash $exe $manifest.publishedExeSHA256

    if((GetBrowser).paused){$null=GetBrowser start}
    $song=(GetBrowser).title
    InvokeCase '35min-visible-playing' {
        if(!(CurrentCard $melos.Id)){throw 'No visible real floating card at soak start.'}
        SamplePhase $melos 'playing-card-visible' 35 $true $false $song
    }
    InvokeCase '5min-after-close-still-playing' {
        $card=CurrentCard $melos.Id
        if(!$card){throw 'No visible real original card to close for controlled comparison.'}
        $null=ClickCard $card $melos.Id @('CloseButton','WideCloseButton','SquareCloseButton','BarCloseButton')
        Start-Sleep -Milliseconds 850
        SamplePhase $melos 'playing-card-closed' 5 $false $false $song
    }
    InvokeCase '10min-after-close-paused-idle' {
        $null=GetBrowser pause
        SamplePhase $melos 'paused-card-closed' 10 $false $true $song
    }
    }
    if($melos.HasExited){throw 'Candidate process did not survive the end of the resource observation.'}
    $null=CheckHash $exe $manifest.publishedExeSHA256
} catch {
    $summary.stoppedAt=$_.Exception.Message
    Say ('FROZEN_QA_STOP '+$summary.stoppedAt)
} finally {
    $summary.completedUtc=[DateTimeOffset]::UtcNow.ToString('o')
    $summary | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $Evidence 'native-chrome.json') -Encoding utf8
    $script:stats | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $Evidence 'resource-samples.json') -Encoding utf8
    foreach($p in $script:children){try{if(!$p.HasExited){$null=$p.CloseMainWindow();if(!$p.WaitForExit(1200)){$p.Kill($true)}}}catch{}}
    foreach($r in $script:firewalls){Remove-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue}
}
$expected=if($SettingsOnly){1}else{7}
if($summary.stoppedAt -or $summary.cases.Count -ne $expected -or @($summary.cases.Values | Where-Object { $_.result -ne 'pass' }).Count){exit 1}
exit 0
