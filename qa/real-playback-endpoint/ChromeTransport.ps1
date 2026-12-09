param([Parameter(Mandatory)][string]$Evidence,[switch]$Soak,[switch]$SwitchBrowser)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REF -cne 'refs/heads/qa/real-playback-endpoint-20261209' -or ![Environment]::UserInteractive) {throw 'Disposable Windows QA only'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if (![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Evidence must be runner temp'}
$work=Join-Path $root ('melos-real-chrome-'+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory $work,$Evidence -Force
$script:children=[Collections.Generic.List[Diagnostics.Process]]::new()
$script:firewalls=[Collections.Generic.List[string]]::new()
$script:stats=[Collections.Generic.List[object]]::new()
$profile=Join-Path $work 'chrome-profile'
$fixture=Join-Path $work 'local-fixture'
$summary=[ordered]@{ melosReleaseSha256=$null; operatingSystem=[Environment]::OSVersion.VersionString;chrome=$null;
    direct=$null; steps=@(); afterClosing=$null; sourceSwitch=$null; soak=$null; stoppedAt=$null; complete=$false }
function Say([string]$line) { Write-Host $line; Add-Content -LiteralPath (Join-Path $Evidence 'native-chrome.txt') -Value $line }
function Quote([string]$value) { '"'+$value+'"' }
function Download([uri]$uri,[string]$dest,[string[]]$allowed) {
    $handler=[Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect=$false
    $http=[Net.Http.HttpClient]::new($handler); $http.Timeout=[TimeSpan]::FromSeconds(75)
    $http.DefaultRequestHeaders.UserAgent.ParseAdd('Melos-Player-Compatibility-CI/1.0')
    try {
        for($n=0; $n -lt 6; $n++) {
            $hostname=$uri.DnsSafeHost
            $allowedHost=@($allowed|Where-Object{
                $candidate=$_
                if($candidate.StartsWith('.')){$hostname.EndsWith($candidate,[StringComparison]::OrdinalIgnoreCase)}else{$hostname -ieq $candidate}
            }).Count -gt 0
            if ($uri.Scheme -ne 'https' -or $uri.UserInfo -or $uri.Port -ne 443 -or !$allowedHost) {
                throw ('Refused nonofficial package host: '+$uri.DnsSafeHost)
            }
            $response=$http.GetAsync($uri,[Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
            try {
                $status=[int]$response.StatusCode
                Say "HTTP $status from HTTPS host $hostname"
                
                if ($status -ge 300 -and $status -lt 400 -and $response.Headers.Location) {
                    $uri=[Uri]::new($uri,$response.Headers.Location)
                    continue
                }
                $null=$response.EnsureSuccessStatusCode()
                $src=$response.Content.ReadAsStream()
                try {
                    $output=[IO.File]::Open($dest,[IO.FileMode]::Create)
                    try { $src.CopyTo($output) } finally { $output.Dispose() }
                } finally { $src.Dispose() }
                Say ('Downloaded from official HTTPS host '+$uri.DnsSafeHost+'; '+(Get-Item -LiteralPath $dest).Length+' bytes')
                return
            } finally { $response.Dispose() }
        }
        throw 'Too many redirects'
    } finally { $http.Dispose() }
}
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
    $rule='Melos expanded QA offline '+[guid]::NewGuid().ToString('N')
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
    throw "Exact owned official release desktop card title not visible: $song"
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
    $s=[ordered]@{ stage=$stage; wallSec=[Math]::Round($watch.Elapsed.TotalSeconds,2);
        oneCoreCPUSeconds=[Math]::Round($p.TotalProcessorTime.TotalSeconds,3);
        threads=$p.Threads.Count; privateMiB=[math]::Round($p.PrivateMemorySize64/1mb,1); rssMiB=[math]::Round($p.WorkingSet64/1mb,1) }
    $script:stats.Add($s)
    if($stage -ne 'soak-sample'){Say ('MEM '+($s|ConvertTo-Json -Compress))}
}
function TestSourceSwitch([Diagnostics.Process]$m,[string]$chromeTitle){
    $edgePaths=@((Join-Path $env:ProgramFiles 'Microsoft/Edge/Application/msedge.exe'))
    $x86=[Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if($x86){$edgePaths+=@(Join-Path $x86 'Microsoft/Edge/Application/msedge.exe')}
    $edge=$edgePaths|Where-Object{Test-Path -LiteralPath $_ -PathType Leaf}|Select-Object -First 1
    if(!$edge){throw 'Official Edge unavailable for independent source handoff'}
    $sig=Sign $edge
    if($sig.status -ne 'Valid' -or $sig.publisher -notmatch '(?i)CN=Microsoft Corporation(?:,|$)'){throw 'Official Edge publisher signature missing'}
    $dir=Join-Path $work 'edge-local-fixture'
    $p=Join-Path $work 'clean-edge-profile'
    & python 'qa/player-compat/fixture.py' $dir
    if($LASTEXITCODE){throw 'Cannot generate the independent Edge tracks'}
    $file=Join-Path $dir 'player.html'
    (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'chrome-fixture.html') -Raw).Replace('title: titles[index]', 'title: visibleTitles[index]').Replace(
        'title: titles[selected]', 'title: visibleTitles[selected]').Replace('const actions = [];','const actions = []; const visibleTitles = ["MelosQA-Edge-Alpha","MelosQA-Edge-Beta"];') |
      Set-Content -LiteralPath $file -Encoding utf8
    $url=[Uri]::new($file).AbsoluteUri
    BlockExternal $edge
    $edgeProcess=StartOwned $edge ('--user-data-dir='+(Quote $p)+' --no-first-run --no-default-browser-check --disable-extensions --disable-sync --disable-background-networking --remote-debugging-address=127.0.0.1 --remote-debugging-port=0 --window-size=805,618 --window-position=11,11 --new-window '+(Quote $url))
    $version=(Get-Item $edge).VersionInfo.ProductVersion
    $null=Pair $chromeTitle $false
    $null=GetBrowser pause
    $chPaused=Pair $chromeTitle $true
    $edgeFirst=GetBrowser start $p $url
    Start-Sleep -Milliseconds 950
    $edgeThen=GetBrowser state $p $url
    if($edgeThen.title -cne 'MelosQA-Edge-Alpha' -or $edgeThen.paused -or $edgeThen.error -or $edgeThen.time-$edgeFirst.time -lt 0.60){
        throw 'Edge did not independently produce moving own local clock before source handoff'
    }
    $edgeCard=FindCard $m.Id 'MelosQA-Edge-Alpha'
    $button=ClickCard $edgeCard $m.Id @('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')
    Start-Sleep -Milliseconds 490
    $edgeAfter=GetBrowser state $p $url
    $chAfter=GetBrowser
    Start-Sleep -Milliseconds 950
    $edgeStable=GetBrowser state $p $url
    if(!$edgeStable.paused -or !$edgeAfter.paused -or $edgeStable.eventCount -ne $edgeThen.eventCount+1 -or
       $edgeStable.lastAction -ne 'pause' -or [Math]::Abs($edgeStable.time-$edgeAfter.time) -gt .06 -or
       !$chAfter.paused -or $chAfter.eventCount -ne $chPaused.after.eventCount -or [Math]::Abs($chAfter.time-$chPaused.after.time) -gt .06){
        throw 'Original Melos card pause did not target Edge exclusively; not a source-switch pass'
    }
    $null=GetBrowser start
    $chResumed=Pair $chromeTitle $false
    $chromeCard=FindCard $m.Id $chromeTitle
    $null=ClickCard $chromeCard $m.Id @('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')
    $chA=Pair $chromeTitle $true 'pause' $chResumed.after.eventCount
    $edgeUnaffected=GetBrowser state $p $url
    if(!$edgeUnaffected.paused -or $edgeUnaffected.eventCount -ne $edgeStable.eventCount -or
        [Math]::Abs($edgeUnaffected.time-$edgeStable.time) -gt .06){throw 'Chrome card pause affected the previously playing Edge source'}
    $null=GetBrowser start
    $null=Pair $chromeTitle $false
    $res=@{ edgeVersion=$version; edgesOnActualClock=@($edgeFirst,$edgeThen,$edgeStable); chromePaused=$chPaused;
        chromeResumed=$chResumed; chromeCardPaused=$chA; edgeUnaffected=$edgeUnaffected; oneRealMelosPid=$m.Id; edgeCardControl=$button }
    Say ('CHROME_EDGE_EXCLUSIVE_SOURCE_HANDOFF '+($res|ConvertTo-Json -Depth 10 -Compress))
    return $res
}
try {
    $chromePaths=@((Join-Path $env:ProgramFiles 'Google/Chrome/Application/chrome.exe'))
    $x86=[Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if($x86){$chromePaths+=@(Join-Path $x86 'Google/Chrome/Application/chrome.exe')}
    $browser=$chromePaths|Where-Object {Test-Path -LiteralPath $_ -PathType Leaf}|Select-Object -First 1
    if(!$browser){throw 'Official Chrome binary not available on this runner'}
    $proof=Sign $browser
    if($proof.status -ne 'Valid' -or $proof.publisher -notmatch '(?i)CN=Google LLC(?:,|$)'){throw 'Do not launch a Chrome binary without valid Google Authenticode'}
    $summary.chrome=@{version=(Get-Item $browser).VersionInfo.ProductVersion;publisher=$proof.publisher;path=[IO.Path]::GetFileName($browser)}
    Say ('CHROME '+($summary.chrome|ConvertTo-Json -Compress))
    & python 'qa/player-compat/fixture.py' $fixture
    if($LASTEXITCODE){throw 'Cannot generate the local two-tone fixture'}
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'chrome-fixture.html') (Join-Path $fixture 'player.html')
    $script:uri=[Uri]::new((Join-Path $fixture 'player.html')).AbsoluteUri
    BlockExternal $browser
    $null=StartOwned $browser ('--user-data-dir='+(Quote $profile)+' --no-first-run --no-default-browser-check --disable-extensions --disable-sync --disable-background-networking --remote-debugging-address=127.0.0.1 --remote-debugging-port=0 --window-size=820,620 --window-position=8,8 --new-window '+(Quote $script:uri))
    $alpha='MelosQA-Tone-Alpha';$beta='MelosQA-Tone-Beta'
    $null=GetBrowser start
    $summary.direct=Pair $alpha $false
    Say ('CHROME_DIRECT_CLOCK '+($summary.direct|ConvertTo-Json -Depth 5 -Compress))
    $zip=Join-Path $work 'MelosOfficial.zip'
    Download 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' $zip @('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
    $summary.melosReleaseSha256=CheckHash $zip '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
    $dist=Join-Path $work 'release'
    Expand-Archive -LiteralPath $zip -DestinationPath $dist
    $exe=ExploreExe $dist @('AFMediaBar.exe')
    BlockExternal $exe
    $conf=Join-Path $work 'melos-profile'
    $null=New-Item -ItemType Directory $conf -Force
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"desktopCard":{"isOpen":true,"lyricsVisible":false,"left":40,"top":40}}}' |
        Set-Content -LiteralPath (Join-Path $conf 'settings.json') -Encoding utf8
    $original=$env:AFMEDIABAR_DATA_DIR
    try{$env:AFMEDIABAR_DATA_DIR=$conf;$melos=StartOwned $exe '--startup'}finally{$env:AFMEDIABAR_DATA_DIR=$original}
    $watch=[Diagnostics.Stopwatch]::StartNew()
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
        Say ('RELEASE_CONTROL '+($summary.steps[-1]|ConvertTo-Json -Depth 7 -Compress))
        Stat $melos $plan.step
    }
    $summary.complete=$true
    Say 'CHROME_TRANSPORT_PASS: official Melos pointer Play, Pause, Resume, Next, Previous; independent actual HTML audio clock and Chrome action event.'
    if($SwitchBrowser){$summary.sourceSwitch=TestSourceSwitch $melos $alpha}
    if($Soak) {
        # Two bounded 10-minute periods: visible playing card; then same playback with card closed.
        $half=10
        for($i=0;$i -lt $half;$i++) {Start-Sleep -Seconds 60; $s=GetBrowser; if($s.paused -or $s.error){throw 'Chrome was not playing at soak sample'};Stat $melos 'soak-visible'}
    }
    $card=FindCard $melos.Id $alpha
    $null=ClickCard $card $melos.Id @('CloseButton','WideCloseButton','SquareCloseButton','BarCloseButton')
    Start-Sleep -Milliseconds 600
    $stillVisible=@(OwnWindows $melos.Id | ForEach-Object{
        $item=FindUia $_ ([Windows.Automation.AutomationElement]::NameProperty) $alpha
        if($item -and !$item.Current.IsOffscreen){$item}}).Count -gt 0
    if($stillVisible){throw 'The closed card still exposes visible fixture title'}
    $summary.afterClosing=Pair $alpha $false
    Say ('CARD_CLOSED_CHROME_CONTINUES '+($summary.afterClosing|ConvertTo-Json -Depth 6 -Compress))
    Stat $melos 'after-close'
    if($Soak) {
        for($i=0;$i -lt $half;$i++) {Start-Sleep -Seconds 60; $s=GetBrowser; if($s.paused -or $s.error){throw 'Chrome was not playing at soak sample'};Stat $melos 'soak-closed'}
        $summary.soak='10 min visible and 10 min after original Close; expected HTML loop returns to beginning. CPU is one-core seconds, not an instantaneous percentage.'
        Say ('SOAK_PASS '+$summary.soak)
    }
} catch { $summary.stoppedAt=$_.Exception.Message; Say ('CHROME_UNVERIFIED '+$summary.stoppedAt) }
finally {
    $summary | ConvertTo-Json -Depth 13 | Set-Content -LiteralPath (Join-Path $Evidence 'native-chrome.json') -Encoding utf8
    $script:stats | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $Evidence 'resource-samples.json') -Encoding utf8
    foreach($p in $script:children){try{if(!$p.HasExited){$null=$p.CloseMainWindow();if(!$p.WaitForExit(1200)){$p.Kill($true)}}}catch{}}
    foreach($r in $script:firewalls){Remove-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue}
}
if(!$summary.complete -or !$summary.afterClosing -or ($Soak -and !$summary.soak) -or ($SwitchBrowser -and !$summary.sourceSwitch)){exit 1}
exit 0
