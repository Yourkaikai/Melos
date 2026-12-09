[CmdletBinding()]
param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
   $env:GITHUB_REF -cne 'refs/heads/qa/melos-apple-public-web-20261209' -or !$env:RUNNER_TEMP){
    throw 'Disposable hosted Windows on the dedicated Apple QA branch only'
}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Evidence must be within runner temp'}
$null=New-Item -ItemType Directory -Force $Evidence
$work=Join-Path $root ('apple-public-web-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Force $work
$script:children=[Collections.Generic.List[Diagnostics.Process]]::new()
$script:rules=[Collections.Generic.List[string]]::new()
$os=Get-CimInstance Win32_OperatingSystem
$tag='87de4b108e848b898929a6796325bde43242093b'
$expectedSong='Get Lucky'
$approvedUrl='https://music.apple.com/us/song/get-lucky/617154366'
$browserName='Chrome'
$summary=[ordered]@{os=$os.Caption;build=$os.BuildNumber;arch=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();
       baseline=$tag; browser=$null; publicPreview=$null; native=$null; packaged=$null; audioDevices=@(); block=$null}
function Note([string]$head,$data){Write-Host ($head+' '+($data|ConvertTo-Json -Depth 15 -Compress))}
function Quote([string]$value){'"'+$value+'"'}
function StartOwned([string]$file,[string]$arguments,[string]$dir){
    $p=Start-Process -FilePath $file -ArgumentList $arguments -WorkingDirectory $dir -PassThru
    $script:children.Add($p)
    return $p
}
function TryField($table,[string]$name){
    if($null -eq $table -or !($table -is [Collections.IDictionary]) -or !$table.Contains($name)){ return $null }
    return $table[$name]
}
function FileSignature([string]$file,[string]$expected){
    $sig=Get-AuthenticodeSignature -LiteralPath $file
    $name=if($sig.SignerCertificate){$sig.SignerCertificate.Subject}else{$null}
    if($sig.Status -ne 'Valid' -or $name -notmatch $expected){throw 'Official local browser executable did not verify against its expected publisher'}
    return @{status=[string]$sig.Status;subject=$name}
}
function Clock([string]$mode){
    $stdout=& node (Join-Path $PSScriptRoot 'public-page.mjs') $profile $mode
    if($LASTEXITCODE){throw "Ordinary Apple browser read failed ($mode)"}
    return ($stdout|ConvertFrom-Json -AsHashtable)
}
function NativeSession([string]$label){
    $stdout=& $probe
    if($LASTEXITCODE){throw 'Windows media-session observation rejected the environment'}
    $value=($stdout|ConvertFrom-Json -AsHashtable)
    Note $label $value
    return $value
}
function IsCurrentPlaying($state){
    $clock=TryField $state 'clock'
    return $clock -and !$clock.paused -and $clock.volume -gt 0 -and !$clock.muted -and $clock.time -lt ($clock.duration-1) -and
        ((TryField $state 'heading') -ccontains $expectedSong)
}
function NativeTrack($state){
    return @((TryField $state 'sessions') | Where-Object {(TryField $_ 'isTargetBrowser') -eq $true -and
        (TryField $_ 'id') -match '(?i)chrome' -and (TryField $_ 'title') -eq $expectedSong})|Select-Object -First 1
}
function OwnWindows([int]$procId){
    $ae=[Windows.Automation.AutomationElement]
    $cond=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,$procId)
    $ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$cond)
}
function FindUia($window,$property,$value){
    $cond=[Windows.Automation.PropertyCondition]::new($property,$value)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants,$cond)
}
function Card([Diagnostics.Process]$m,[int]$seconds=5){
    $ae=[Windows.Automation.AutomationElement]
    $until=[DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $m.Refresh()
        if($m.HasExited){return $null}
        foreach($w in @(OwnWindows $m.Id)){
            $label=FindUia $w ($ae::NameProperty) $expectedSong
            if($null -eq $label -or $label.Current.IsOffscreen){continue}
            $buttons=[ordered]@{}
            foreach($id in @('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton','PrevButton','WidePrevButton','SquarePrevButton','BarPrevButton',
                'NextButton','WideNextButton','SquareNextButton','BarNextButton','ProgressSlider','WideProgressSlider','SquareProgressSlider','BarProgressSlider')){
                $c=FindUia $w ($ae::AutomationIdProperty) $id
                if($c -and !$c.Current.IsOffscreen -and $c.Current.ProcessId -eq $m.Id){$buttons[$id]=$c}
            }
            return @{label=$label.Current.Name;window=$w.Current.Name;buttons=$buttons}
        }
        Start-Sleep -Milliseconds 160
    }while([DateTime]::UtcNow -lt $until)
    return $null
}
function PublicButtonStates($card){
    $result=[ordered]@{}
    foreach($k in $card.buttons.Keys){$result[$k]=$card.buttons[$k].Current.IsEnabled}
    return $result
}
function InvokePlay($card){
    foreach($id in @('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')){
        $b=$card.buttons[$id]
        if(!$b -or !$b.Current.IsEnabled){continue}
        $p=$null
        if($b.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$p)){
            $p.Invoke()
            return $id
        }
    }
    return $null
}
try {
    Note 'HOST' @{os=$summary.os;build=$summary.build;architecture=$summary.arch;interactive=[Environment]::UserInteractive}
    if(![Environment]::UserInteractive){throw 'No interactive Windows guest'}
    $summary.audioDevices=@(Get-PnpDevice -Class AudioEndpoint -PresentOnly -ErrorAction SilentlyContinue|Select-Object FriendlyName,Status)
    foreach($svc in @('AudioEndpointBuilder','Audiosrv')){try{Start-Service $svc}catch{}}
    git diff --quiet $tag HEAD -- src/
    if($LASTEXITCODE){throw 'QA branch must use the unmodified V1.4.2 product'}
    node --check (Join-Path $PSScriptRoot 'public-page.mjs')
    if($LASTEXITCODE){throw 'Public preview observation script parsing failed'}
    $candidates=@(
        (Join-Path $env:ProgramFiles 'Google\Chrome\Application\chrome.exe'),
        (Join-Path $env:LOCALAPPDATA 'Google\Chrome\Application\chrome.exe')
    )
    $p86=[Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if($p86){$candidates+=(Join-Path $p86 'Google\Chrome\Application\chrome.exe')}
    $browser=@($candidates|Where-Object {Test-Path -LiteralPath $_ -PathType Leaf})|Select-Object -First 1
    if(!$browser){throw 'No preinstalled genuine Google Chrome in the hosted guest'}
    $summary.browser=@{name=$browserName;version=(Get-Item -LiteralPath $browser).VersionInfo.ProductVersion;publisher=(FileSignature $browser '(?i)Google')}
    Note 'BROWSER' $summary.browser
    $dist=Join-Path $work 'original-melos'
    $zip=Join-Path $work 'MelosOfficial.zip'
    Invoke-WebRequest -Uri 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' -OutFile $zip -TimeoutSec 70
    $sha=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    if($sha -cne '61088A49A1DBB9D8907CC0CCF94961FA50F4C0C0455996EFD6DC8A6BCC9A20B2'){throw 'Official V1.4.2 release SHA-256 mismatch'}
    Expand-Archive -LiteralPath $zip -DestinationPath $dist
    $apps=@(Get-ChildItem -LiteralPath $dist -Filter 'AFMediaBar.exe' -Recurse -File)
    if($apps.Count -ne 1){throw 'Verified Melos package did not contain exactly one AFMediaBar exe'}
    $melosExe=$apps[0].FullName
    $rule='isolated QA Melos offline '+[guid]::NewGuid().ToString('N')
    $null=New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program $melosExe -Action Block -Profile Any
    $script:rules.Add($rule)
    $p=Join-Path $work 'melos-profile'
    $null=New-Item -ItemType Directory -Force $p
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"desktopCard":{"isOpen":true,"lyricsVisible":false,"left":40,"top":40}}}' | 
        Set-Content -LiteralPath (Join-Path $p 'settings.json') -Encoding utf8
    $env:AFMEDIABAR_DATA_DIR=$p
    $melos=StartOwned $melosExe '--startup' (Split-Path -Parent $melosExe)
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    dotnet build (Join-Path $PSScriptRoot 'ObserveAppleWebSmtc.csproj') -c Release -o (Join-Path $work 'observer')
    if($LASTEXITCODE){throw 'Native Windows observation did not build'}
    $probe=Join-Path $work 'observer/ObserveAppleWebSmtc.exe'

    $profile=Join-Path $work 'chrome-profile'
    $null=New-Item -ItemType Directory -Force $profile
    # Load the verified publicly advertised Apple song page using normal browser security and codec policies.
    $argsList=@('--no-first-run','--no-default-browser-check','--disable-sync','--remote-debugging-address=127.0.0.1',
       '--remote-debugging-port=0',"--user-data-dir=$(Quote $profile)",(Quote $approvedUrl)) -join ' '
    $chrome=StartOwned $browser $argsList (Split-Path -Parent $browser)
    $summary.publicPreview=Clock 'start'
    Note 'PUBLIC_PREVIEW' $summary.publicPreview
    $last=TryField $summary.publicPreview 'last'
    if(!(TryField $summary.publicPreview 'advancing') -or !(IsCurrentPlaying $last)){
        $summary.block='The actual signed-out Apple webpage did not yield an independently advancing media clock for the exact track; no Melos control conclusion'
        $summary.native=NativeSession 'SMTC_WITHOUT_PLAYBACK'
        return
    }

    $summary.native=[ordered]@{playing=(NativeSession 'SMTC_WHILE_PLAYING');pause=$null;resume=$null}
    $card=Card $melos
    $summary.packaged=[ordered]@{title=$null;sha256=$sha;controls=$null;pause=$null;resume=$null;next=$null;previous=$null;seek=$null;note=$null}
    if(!$card){
        $summary.packaged.note='No currently visible exact Apple preview title inside the original Melos desktop card'
        return
    }
    $summary.packaged.title=$card.label
    $summary.packaged.controls=PublicButtonStates $card
    $before=Clock 'state'
    if(!(IsCurrentPlaying $before)){
        $summary.packaged.note='No independent active browser clock before the original card action'
        return
    }
    $pauseButton=InvokePlay $card
    if(!$pauseButton){
        $summary.packaged.note='Card recognized the preview, but an actual Play/Pause UI button could not be invoked'
        return
    }
    Start-Sleep -Milliseconds 575
    $paused=Clock 'state'
    Start-Sleep -Milliseconds 750
    $still=Clock 'state'
    $pc=TryField $paused 'clock'; $sc=TryField $still 'clock'
    $pausedProof=$pc -and $sc -and $pc.paused -and $sc.paused -and [Math]::Abs($pc.time-$sc.time) -le 0.15 -and
       ((TryField $still 'heading') -ccontains $expectedSong)
    $summary.packaged.pause=@{button=$pauseButton;before=$before;after=$paused;still=$still;realClockPaused=[bool]$pausedProof}
    $summary.native.pause=NativeSession 'SMTC_AFTER_PACKAGED_PAUSE'
    if($pausedProof){
        $card=Card $melos 2
        if($card){
            $resumeButton=InvokePlay $card
            if($resumeButton){
                Start-Sleep -Milliseconds 650
                $first=Clock 'state'
                Start-Sleep -Milliseconds 950
                $last=Clock 'state'
                $f=TryField $first 'clock';$l=TryField $last 'clock'
                $resumed= (IsCurrentPlaying $last) -and $f -and $l -and $l.time-$f.time -ge 0.35
                $summary.packaged.resume=@{button=$resumeButton;first=$first;last=$last;realClockAdvanced=[bool]$resumed}
                $summary.native.resume=NativeSession 'SMTC_AFTER_PACKAGED_RESUME'
            }
        }
    }
    $exact=NativeTrack $summary.native.playing
    $reason='This is one signed-out sample preview with no verified next or previous queue; no click'
    $summary.packaged.next=@{advertised=(TryField $exact 'next');verified=$false;note=$reason}
    $summary.packaged.previous=@{advertised=(TryField $exact 'previous');verified=$false;note=$reason}
    $summary.packaged.seek=@{advertised=(TryField $exact 'seek');verified=$false;note='Only a supported seek inside the public preview would count; not inferred from the slider'}
}catch{
    $summary.block=$_.Exception.Message
    Note 'BLOCKED' @{reason=$summary.block}
}finally{
    $summary|ConvertTo-Json -Depth 20|Set-Content -LiteralPath (Join-Path $Evidence 'result.json') -Encoding utf8
    Note 'RESULT' $summary
    foreach($app in $script:children){
        try{if(!$app.HasExited){$null=$app.CloseMainWindow();if(!$app.WaitForExit(1700)){$app.Kill($true)}}}catch{}
    }
    foreach($name in $script:rules){Remove-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue}
}
