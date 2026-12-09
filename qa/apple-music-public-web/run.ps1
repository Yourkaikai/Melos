[CmdletBinding()]
param([Parameter(Mandatory)][string]$Evidence,[ValidateSet('Chrome','Firefox')][string]$Engine='Chrome')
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
$browserName=$Engine
$script:driverSessionRoot=$null
. (Join-Path $PSScriptRoot 'HostedBrowser.ps1')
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
    $stdout=& node (Join-Path $PSScriptRoot 'public-page.mjs') $profile $mode ($Engine.ToLowerInvariant())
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
        (TryField $_ 'id') -match [Regex]::Escape($Engine) -and (TryField $_ 'title') -eq $expectedSong})|Select-Object -First 1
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
function Card([Diagnostics.Process]$m,[int]$seconds=5,[string]$song=$expectedSong){
    $ae=[Windows.Automation.AutomationElement]
    $until=[DateTime]::UtcNow.AddSeconds($seconds)
    do {
        $m.Refresh()
        if($m.HasExited){return $null}
        foreach($w in @(OwnWindows $m.Id)){
            $label=FindUia $w ($ae::NameProperty) $song
            if($null -eq $label -or $label.Current.IsOffscreen){continue}
            $buttons=[ordered]@{}
            foreach($id in @('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton','PreviousButton','PrevButton','WidePrevButton','SquarePrevButton','BarPrevButton',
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
function InvokePackagedQueueButton($card,[bool]$previous){
    $ids=if($previous){@('PreviousButton','PrevButton','WidePrevButton','SquarePrevButton','BarPrevButton')}else{
        @('NextButton','WideNextButton','SquareNextButton','BarNextButton')
    }
    foreach($id in $ids){
        $visibleControl=$card.buttons[$id]
        if(!$visibleControl -or !$visibleControl.Current.IsEnabled){continue}
        $invoke=$null
        if($visibleControl.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$invoke)){
            $invoke.Invoke()
            return $id
        }
    }
    return $null
}
function AppleNowTitle($reading){
    return (TryField (TryField $reading 'session') 'title')
}
function ObserveQueueChange([string]$current,[string]$desired=''){
    $out=[ordered]@{changed=$false;title=$null;first=$null;last=$null;restart=$false;blocked=$false}
    for($i=0;$i -lt 10;$i++){
        Start-Sleep -Milliseconds 250
        $state=Clock 'state'
        $out.last=$state
        if((TryField $state 'block') -or (@(TryField $state 'gate').Count -gt 0 -and $null -ne (TryField $state 'gate'))){$out.blocked=$true;return $out}
        $session=AppleNowTitle $state
        $clock=TryField $state 'clock'
        if($session -and $clock -and $clock.time -lt 4 -and $session -eq $current){
            $out.restart=$true
        }
        if(!$session -or $session -eq $current -or ($desired -and $session -ne $desired) -or !$clock -or $clock.paused){continue}
        if(!$out.first -or (AppleNowTitle $out.first) -ne $session){$out.first=$state;continue}
        if($clock.time-(TryField $out.first 'clock').time -ge .25){
            $out.changed=$true;$out.title=$session;return $out
        }
    }
    return $out
}
function SendPackagedSeek($card,[int]$melosId,[double]$ratio){
    if($ratio -le .15 -or $ratio -ge .75){return @{clicked=$false;note='Target must be well inside the public preview'}}
    foreach($id in @('ProgressSlider','WideProgressSlider','SquareProgressSlider','BarProgressSlider')){
        $slider=$card.buttons[$id]
        if(!$slider -or !$slider.Current.IsEnabled){continue}
        $r=$slider.Current.BoundingRectangle
        if($r.Width -le 10 -or $r.Height -le 2){continue}
        $x=[int][Math]::Round($r.Left+$r.Width*$ratio)
        $y=[int][Math]::Round($r.Top+$r.Height/2)
        if([AppleWpCardClick]::OwnerAt($x,$y) -ne $melosId){
            return @{clicked=$false;note='Original Melos progress rectangle not the actual topmost owned window at the target point'}
        }
        $hit=[Windows.Automation.AutomationElement]::FromPoint([Windows.Point]::new($x,$y))
        $tree=[Windows.Automation.TreeWalker]::RawViewWalker
        $owned=$false
        for($h=0;$hit -and $h -lt 9;$h++){
            if($hit.Current.ProcessId -eq $melosId -and $hit.Current.AutomationId -eq $id){$owned=$true;break}
            $hit=$tree.GetParent($hit)
        }
        if(!$owned){return @{clicked=$false;note='UIA point did not belong to the verified same-track slider'}}
        return @{clicked=([AppleWpCardClick]::Click($x,$y));id=$id;ratio=$ratio}
    }
    return @{clicked=$false;note='No enabled original-package slider was visible'}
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
    $verifiedBrowser=ResolvePublicBrowser $Engine
    $browser=$verifiedBrowser.path
    $summary.browser=@{name=$Engine;version=$verifiedBrowser.version;publisher=$verifiedBrowser.publisher;driver=$null}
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
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"desktopCard":{"isOpen":true,"topmost":true,"lyricsVisible":false,"left":40,"top":40}}}' | 
        Set-Content -LiteralPath (Join-Path $p 'settings.json') -Encoding utf8
    $env:AFMEDIABAR_DATA_DIR=$p
    $melos=StartOwned $melosExe '--startup' (Split-Path -Parent $melosExe)
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    Add-Type -Path (Join-Path $PSScriptRoot 'automation/VerifiedCardPointer.cs')
    dotnet build (Join-Path $PSScriptRoot 'ObserveAppleWebSmtc.csproj') -c Release -o (Join-Path $work 'observer')
    if($LASTEXITCODE){throw 'Native Windows observation did not build'}
    $probe=Join-Path $work 'observer/ObserveAppleWebSmtc.exe'

    $profile=Join-Path $work 'chrome-profile'
    $null=New-Item -ItemType Directory -Force $profile
    # Load the verified publicly advertised Apple song page using normal browser security and codec policies.
    $summary.browser.driver=OpenPublicBrowser $Engine $browser $profile $approvedUrl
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
    $summary.packaged=[ordered]@{title=$null;sha256=$sha;controls=$null;pause=$null;resume=$null;next=$null;previous=$null;seek=$null;applePageQueueSignals=$null;note=$null}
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

    $summary.packaged.seek=[ordered]@{advertised=(TryField $exact 'seek');verified=$false;input=$null;before=$null;after=$null;expected=$null;note=$null}
    if($summary.packaged.seek.advertised -eq $true -and (TryField $summary.packaged.resume 'realClockAdvanced') -eq $true){
        $ratio=.42
        $beforeSeek=Clock 'state'
        $sliderCard=Card $melos 2
        $raw=TryField $beforeSeek 'clock'
        if($sliderCard -and $raw -and (IsCurrentPlaying $beforeSeek) -and $raw.time -lt $raw.duration*$ratio-7){
            $summary.packaged.seek.before=$beforeSeek
            $summary.packaged.seek.expected=$raw.duration*$ratio
            $seekPress=SendPackagedSeek $sliderCard $melos.Id $ratio
            $summary.packaged.seek.input=$seekPress
            if($seekPress.clicked){
                for($i=0;$i -lt 5;$i++){
                    Start-Sleep -Milliseconds 270
                    $afterSeek=Clock 'state'
                    $summary.packaged.seek.after=$afterSeek
                    $read=TryField $afterSeek 'clock'
                    if($read -and (IsCurrentPlaying $afterSeek) -and $read.time-$raw.time -gt 7 -and
                      [Math]::Abs($read.time-$summary.packaged.seek.expected) -le 3){
                        $summary.packaged.seek.verified=$true
                        break
                    }
                }
                $summary.native.seek=NativeSession 'SMTC_AFTER_PACKAGED_SEEK'
            } else { $summary.packaged.seek.note=(TryField $seekPress 'note') }
        }else {$summary.packaged.seek.note='Same-track card or early live preview baseline unavailable before the interior seek'}
    }else {$summary.packaged.seek.note='A verified running baseline and an advertised seek capability are both required'}
    $view=Clock 'inventory'
    $summary.packaged.applePageQueueSignals=@((TryField $view 'visibleControls')|Where-Object{
           $_.label -match '^(?i)(Previous|Next|Up Next|Playing Next|Queue)(?: Track| Song)?$' }|
        Select-Object -Property label,disabled,actualHit)

    if((TryField $summary.packaged.resume 'realClockAdvanced') -eq $true -and $exact -and 
       $summary.packaged.applePageQueueSignals.Count -gt 0 -and
       (AppleNowTitle $view) -eq $expectedSong -and (IsCurrentPlaying $view)){
        # Apple's current public page explicitly shows its controls and emits SMTC capabilities.
        # Treat the actual independent page metadata plus media clock as the only proof of a track change.
        $liveCard=Card $melos 2
        if($liveCard -and $summary.packaged.next.advertised -eq $true -and @($summary.packaged.applePageQueueSignals |
            Where-Object {!$_.disabled -and $_.label -match '^(?i)next(?: track| song)?$'}).Count -gt 0){
            $pressed=InvokePackagedQueueButton $liveCard $false
            if($pressed){
                $next=ObserveQueueChange $expectedSong
                $summary.packaged.next=@{advertised=$true;input=$pressed;verified=[bool]$next.changed;observed=$next;
                    note='Only a changed public Apple page title with its own advancing clock counts as next track'}
                $summary.native.next=NativeSession 'SMTC_AFTER_PACKAGED_NEXT'
                if(!$next.blocked -and $next.changed -and $summary.packaged.previous.advertised -eq $true){
                    $newTrack=Card $melos 2 $next.title
                    if($newTrack){
                        $previousPressed=InvokePackagedQueueButton $newTrack $true
                        if($previousPressed){
                            $back=ObserveQueueChange $next.title $expectedSong
                            $summary.packaged.previous=@{advertised=$true;input=$previousPressed;verified=[bool]$back.changed;observed=$back;
                                note='Return to the original playing title required; same-song restart is a different, separately recorded outcome'}
                            $summary.native.previous=NativeSession 'SMTC_AFTER_PACKAGED_PREVIOUS'
                        }
                    }
                }
            }
        }
    }
}catch{
    $summary.block=$_.Exception.Message
    Note 'BLOCKED' @{reason=$summary.block}
}finally{
    if($script:driverSessionRoot){
        try{$null=Invoke-RestMethod -Uri $script:driverSessionRoot -Method Delete -TimeoutSec 6}catch{}
    }
    $summary|ConvertTo-Json -Depth 20|Set-Content -LiteralPath (Join-Path $Evidence 'result.json') -Encoding utf8
    Note 'RESULT' $summary
    foreach($app in $script:children){
        try{if(!$app.HasExited){$null=$app.CloseMainWindow();if(!$app.WaitForExit(1700)){$app.Kill($true)}}}catch{}
    }
    foreach($name in $script:rules){Remove-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue}
}
