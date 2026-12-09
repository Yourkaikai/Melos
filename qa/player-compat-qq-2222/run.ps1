param(
    [Parameter(Mandatory)][string]$Evidence
)
$Player='qq'
$Probe=Join-Path $env:RUNNER_TEMP 'melos-qq-probe/MelosExpandedQaProbe.exe'
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP){throw 'Disposable GitHub-hosted Windows only'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Evidence must be within runner temp'}
$null=New-Item -ItemType Directory -Path $Evidence -Force
$work=Join-Path $root ('melos-exp-'+$Player+'-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $work
$script:children=[Collections.Generic.List[Diagnostics.Process]]::new()
$script:firewalls=[Collections.Generic.List[string]]::new()
$os=Get-CimInstance Win32_OperatingSystem
$arch=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
$summary=[ordered]@{os=$os.Caption;build=$os.BuildNumber;architecture=$arch;target=$Player;productCommit='87de4b108e848b898929a6796325bde43242093b';
    interactive=[Environment]::UserInteractive;session=(Get-Process -Id $PID).SessionId;officialDownload=$null;install=$null;plugin=$null;
    launch=$null;localInput=$null;renderer=$null;sourceProbe=$null;release=$null;audioDevices=$null;block=$null}
function Say([string]$text) { Write-Host $text; Add-Content -LiteralPath (Join-Path $Evidence 'run.txt') -Value $text }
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
                if ($dest.EndsWith('QQMusic_Setup_2222.exe')) { $summary.officialDownload.redirectHosts+=@(@{host=$hostname;status=$status}) }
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
function PeMachine([string]$file) {
    $r=[IO.BinaryReader]::new([IO.File]::OpenRead($file))
    try {
        $r.BaseStream.Position=60; $pe=$r.ReadInt32()
        $r.BaseStream.Position=$pe+4
        switch ($r.ReadUInt16()) { 0x8664 {'x64'}; 0x14c {'x86'}; 0xaa64 {'ARM64'}; 0xa641 {'ARM64EC'}; 0xa64e {'ARM64X'}; default {'unknown'} }
    } finally { $r.Dispose() }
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
function InvokeUia($control) {
    if ($null -eq $control -or !$control.Current.IsEnabled) { return $false }
    $pattern=$null
    if (!$control.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) { return $false }
    $pattern.Invoke()
    return $true
}

function Record([string]$tag,$value) { Say ($tag+' '+($value|ConvertTo-Json -Depth 12 -Compress)) }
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
function InstallQq {
    $package=Join-Path $work 'QQMusic_Setup_2222.exe'
    $dest=Join-Path $work 'qq-music'
    $uri='https://c.y.qq.com/cgi-bin/file_redirect.fcg?bid=dldir&file=ecosfile%2Fmusic_clntupate%2Fpc%2Fother%2FQQMusic_Setup_2222.exe&sign=1-b8b7717ca56925682c96630879508d7f0868b3ee8999d33a7db7e19299adf01b-69eb199f'
    $digest='FB0EF24D347AFF281722E68139727DAE548804907040AC0B17B17C562F2599F1'
    $publisherPattern='(?i)(?:CN|O)\s*=\s*"?[^,"]*(?:Tencent|腾讯)'
    $summary.officialDownload=[ordered]@{manifest='https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/t/Tencent/QQMusic/22.22/Tencent.QQMusic.installer.yaml';
        packageVersion='22.22';source=$uri;stage='Tencent HTTPS origin requested';
        redirectHosts=@();expectedSha256=$digest;actualSha256=$null;authenticode=$null;verified=$false}
    Record 'REQUESTED_ORIGIN' $summary.officialDownload
    Download $uri $package @('.qq.com')
    $summary.officialDownload.stage='downloaded; digest and signature not yet checked'
    $summary.officialDownload.actualSha256=(Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash
    $null=CheckHash $package $digest
    $signature=Sign $package
    $summary.officialDownload.authenticode=$signature
    if($signature.status -ne 'Valid' -or $signature.publisher -notmatch $publisherPattern) {
        throw 'QQ installer not executed: verified manufacturer Tencent Authenticode required in addition to the WinGet SHA-256'
    }
    $summary.officialDownload.verified=$true
    $summary.officialDownload.stage='verified fixed WinGet SHA-256 and valid Tencent Authenticode'
    if($env:GITHUB_OUTPUT){'verified=true' | Add-Content -LiteralPath $env:GITHUB_OUTPUT}
    Record 'VERIFIED_ORIGIN' $summary.officialDownload
    $summary.install=[ordered]@{kind='attempting manifest-documented installation; no post-install launch';success=$false;exitCode=$null}
    # See the pinned public WinGet manifest: silence=1 and runafterinstall=no.
    # Do not elevate, click any agreement, alter protections, or use package hash overrides.
    BlockExternal $package
    $setup=StartOwned $package ('silence=1 runafterinstall=no installdir="'+$dest+'"')
    if(!$setup.WaitForExit(85000)){throw 'Verified official QQ installer did not exit in 85 seconds; no buttons or agreements were acted on'}
    $setup.Refresh()
    $summary.install.exitCode=$setup.ExitCode
    if($setup.ExitCode -ne 0){throw "Verified official QQ installer exited $($setup.ExitCode)"}
    $locations=@($dest,(Join-Path $env:ProgramFiles 'Tencent\QQMusic'),(Join-Path $env:ProgramFiles 'QQMusic'),
        (Join-Path $env:LOCALAPPDATA 'Tencent\QQMusic'),(Join-Path $env:LOCALAPPDATA 'Programs\QQMusic'))
    $x86=[Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if($x86){$locations+=@((Join-Path $x86 'Tencent\QQMusic'),(Join-Path $x86 'QQMusic'))}
    $bin=$null
    for($i=0;!$bin -and $i -lt 20;$i++) {
        foreach($folder in $locations) {
            if((Test-Path -LiteralPath $folder -PathType Container)){
                $files=@(Get-ChildItem -LiteralPath $folder -Filter 'QQMusic.exe' -Recurse -File -ErrorAction SilentlyContinue)
                if($files.Count -gt 0) {$bin=$files[0].FullName;break}
            }
        }
        if(!$bin){Start-Sleep -Milliseconds 400}
    }
    if(!$bin){throw 'QQ installer reported success, but no expected QQMusic.exe was found in verified test/default locations'}
    $signature=Sign $bin
    $iv=(Get-Item -LiteralPath $bin).VersionInfo
    $summary.install=[ordered]@{kind='actual installation from the signed Tencent setup (not extracted only)';file=[IO.Path]::GetFileName($bin);
        appVersion=$iv.ProductVersion;fileVersion=$iv.FileVersion;peArchitecture=(PeMachine $bin);
        authenticode=$signature;success=$true;launchAuthorized=$false}
    Record 'APP' $summary.install
    if($signature.status -ne 'Valid' -or $signature.publisher -notmatch $publisherPattern) {
        throw 'Installed QQMusic.exe was not started: valid Tencent Authenticode required'
    }
    $summary.install.launchAuthorized=$true
    return $bin
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Pod {
    [DllImport("kernel32.dll", SetLastError=true)]
    public static extern bool IsWow64Process2(IntPtr h, out ushort machine, out ushort native);
    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();
}
'@
function ProcModes([Diagnostics.Process]$app) {
    [ushort]$machine=0;[ushort]$native=0
    $okay=[Pod]::IsWow64Process2($app.Handle,[ref]$machine,[ref]$native)
    return @{observed=$okay;processMachine=('0x{0:x}' -f $machine);nativeMachine=('0x{0:x}' -f $native)}
}
function KeepPlayer([Diagnostics.Process]$p,[string]$file,[int]$seconds=8){
    $until=[DateTime]::UtcNow.AddSeconds($seconds)
    $name=[IO.Path]::GetFileNameWithoutExtension($file)
    do {
        $p.Refresh()
        if(!$p.HasExited -and $p.Path -ieq $file -and $p.MainWindowHandle -ne 0){return $p}
        $same=@(Get-Process -Name $name -ErrorAction SilentlyContinue | Where-Object {$_.Path -ieq $file -and $_.SessionId -eq $summary.session -and $_.MainWindowHandle -ne 0 })
        if($same.Count){ return $same[0] }
        Start-Sleep -Milliseconds 260
    }while([DateTime]::UtcNow -lt $until)
    $p.Refresh()
    if(!$p.HasExited -and $p.Path -ieq $file){return $p}
    throw 'No owned verified player executable remained alive'
}
function AppWindows([Diagnostics.Process]$p) {
    $ae=[Windows.Automation.AutomationElement]
    $outputs=[Collections.Generic.List[object]]::new()
    foreach($w in @(OwnWindows $p.Id)){
        $short=[Collections.Generic.List[string]]::new()
        foreach($el in @($w.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition))|Select-Object -First 170){
            $label=$el.Current.Name
            if($label -and !($short.Contains($label))){$short.Add($label.Substring(0,[Math]::Min(130,$label.Length)))}
        }
        $outputs.Add(@{title=$w.Current.Name;labels=@($short | Select-Object -First 80)})
    }
    return @($outputs)
}
function OpenNativeFixture([Diagnostics.Process]$p,[string]$wav) {
    # Act only if an actual standard file-open dialog appears under the launched player PID.
    if(!$p.MainWindowHandle){return @{attempted=$false;reason='player window is not visible'}}
    Add-Type -AssemblyName System.Windows.Forms
    $null=[Pod]::SetForegroundWindow($p.MainWindowHandle)
    Start-Sleep -Milliseconds 120
    if([Pod]::GetForegroundWindow() -ne $p.MainWindowHandle){return @{attempted=$false;reason='could not verify the owned foreground window'}}
    [System.Windows.Forms.SendKeys]::SendWait('^o')
    $ae=[Windows.Automation.AutomationElement]
    $until=[DateTime]::UtcNow.AddSeconds(2.2)
    do {
        $all=@(OwnWindows $p.Id)
        foreach($w in $all){
            if($w.Current.ClassName -ne '#32770'){continue}
            $edit=FindUia $w ($ae::AutomationIdProperty) '1148'
            $ok=FindUia $w ($ae::AutomationIdProperty) '1'
            $pattern=$null
            if($edit -and $ok -and $edit.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$pattern)){
                $pattern.SetValue($wav)
                $invoked=InvokeUia $ok
                return @{attempted=$true;actualDialog=$w.Current.Name;submitted=$invoked}
            }
        }
        Start-Sleep -Milliseconds 180
    }while([DateTime]::UtcNow -lt $until)
    return @{attempted=$true;submitted=$false;reason='no verified owned file-open control'}
}
function RunProbe([string]$name,[bool]$inspect=$false) {
    $probeExe=(Resolve-Path -LiteralPath $Probe).Path
    $out=Join-Path $Evidence ($name+'.ndjson')
    $err=Join-Path $Evidence ($name+'-errors.txt')
    $args=$Player;if($inspect){$args+=' --inspect'}
    $p=Start-Process -FilePath $probeExe -ArgumentList $args -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
    $script:children.Add($p)
    if(!$p.WaitForExit(95000) -or $p.ExitCode -ne 0){throw 'Tagged readback probe did not complete normally'}
    $outRows=@(Get-Content -LiteralPath $out | ForEach-Object {Write-Host $_;if($_.StartsWith('{')){$_|ConvertFrom-Json -AsHashtable}})
    return @($outRows|Where-Object {$_.stage -eq 'result'})[0]
}
function SessionMatch($row,[string]$state,[string]$id='', [string]$title='') {
    return ($null -ne $row -and $row.Id -match '(?i)QQMusic|Tencent' -and
        $row.Title -match '(?i)^MelosQA-Tone-(Alpha|Beta)(\.wav)?
    $zip=Join-Path $work 'MelosOfficial.zip'
    Download 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' $zip @('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
    $sha=CheckHash $zip '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
    $dist=Join-Path $work 'release'
    Expand-Archive -LiteralPath $zip -DestinationPath $dist
    $exe=ExploreExe $dist @('AFMediaBar.exe')
    BlockExternal $exe
    $profile=Join-Path $work 'release-profile'
    $null=New-Item -ItemType Directory -Path $profile
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"desktopCard":{"isOpen":true,"lyricsVisible":false,"left":40,"top":40}}}' |
        Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
    $old=$env:AFMEDIABAR_DATA_DIR;try{$env:AFMEDIABAR_DATA_DIR=$profile;$m=StartOwned $exe '--startup'}finally{$env:AFMEDIABAR_DATA_DIR=$old}
    $ae=[Windows.Automation.AutomationElement]
    $until=[DateTime]::UtcNow.AddSeconds(14)
    do {
        $m.Refresh();if($m.HasExited){break}
        foreach($win in @(OwnWindows $m.Id)){
            foreach($line in @('MelosQA-Tone-Alpha','MelosQA-Tone-Beta','MelosQA-Tone-Alpha.wav','MelosQA-Tone-Beta.wav')){
                $x=FindUia $win ($ae::NameProperty) $line
                if($x -and !$x.Current.IsOffscreen){
                    $transport=PackagedTransport $m $win
                    return @{started=$true;titleVisible=$line;transportTested=$transport.tested;transport=$transport;sha256=$sha}
                }
            }
        }
        Start-Sleep -Milliseconds 350
    }while([DateTime]::UtcNow -lt $until)
    return @{started=!$m.HasExited;titleVisible=$null;transportTested=$false;sha256=$sha;note='No visible exact fixture title in official desktop card; no UI transport claim'}
}
try {
    Record 'HOST' @{os=$summary.os;build=$summary.build;architecture=$arch;interactive=$summary.interactive;session=$summary.session}
    foreach($id in @('AudioEndpointBuilder','Audiosrv')){try {Start-Service $id}catch {Say ('Audio service blocked: '+$_.Exception.Message)}}
    $summary.audioDevices=@(Get-CimInstance Win32_SoundDevice | Select-Object -ExpandProperty Name)
    $fx=Join-Path $work 'fixture'
    & python (Join-Path $PSScriptRoot '../player-compat/fixture.py') $fx
    if($LASTEXITCODE){throw 'Fixture generation failed'}
    $a=Join-Path $fx 'MelosQA-Tone-Alpha.wav'
    $m3u=Join-Path $fx 'play.m3u8'
    $bin=InstallQq
    # No product harness build unless the actual vendor package was eligible and installed.
    dotnet build qa/player-compat-expanded/ExpandedProbe.csproj -c Release -o (Split-Path -Parent $Probe)
    if($LASTEXITCODE){throw 'Exact V1.4.2 source probe failed to build after installation'}
    BlockExternal $bin
    $pExe=(Resolve-Path -LiteralPath $Probe).Path; BlockExternal $pExe
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $proc=StartOwned $bin (Quote $a)
    $p=KeepPlayer $proc $bin
    if($p.Id -ne $proc.Id){$script:children.Add($p)}
    $summary.launch=@{success=$true;pid=$p.Id;title=$p.MainWindowTitle;processMode=(ProcModes $p);ownedExe=[IO.Path]::GetFileName($bin)}
    Record 'LAUNCHED' $summary.launch
    $summary.localInput=@{method='passed the original tagged synthetic WAV by command line';fixture=$true}
    Start-Sleep -Milliseconds 1200
    $carrier=RunProbe 'initial' $true
    if(!$carrier.engineFixture -and !$carrier.nativeFixture){
        try{$summary.localInput.openFileDialog=OpenNativeFixture $p $a}catch{$summary.localInput.openFileDialog=@{error=$_.Exception.Message}}
    }
    $first=@(AppWindows $p);Start-Sleep -Milliseconds 2100;$second=@(AppWindows $p)
    $summary.renderer=@{first=$first;second=$second;note='actual owned app UIA only; no media state is inferred just from a title'}
    $summary.renderer|ConvertTo-Json -Depth 9|Set-Content -LiteralPath (Join-Path $Evidence 'player-windows.json')
    $baseline=RunProbe 'pre-release' $true
    if(!$baseline.nativeFixture){
        $summary.localInput.qqSmtcSetting=TryEnableOwnSmtc $p
        if($summary.localInput.qqSmtcSetting.enabled){
            $restartMedia=StartOwned $bin (Quote $a)
            $baseline=RunProbe 'pre-release-smtc-enabled' $true
        }
    }
    if($baseline.engineFixture -or $baseline.nativeFixture){ $summary.release=ReleaseCheck }
    else {$summary.release=@{started=$false;note='Source fixture not detected; not counted as a packaged Melos failure without verified source input'}}
    $summary.sourceProbe=RunProbe 'tagged-source'
} catch { $summary.block=$_.Exception.Message; Say ('BLOCKED '+$summary.block) }
finally {
    $summary|ConvertTo-Json -Depth 16|Set-Content -LiteralPath (Join-Path $Evidence 'result.json') -Encoding utf8
    $s=[ordered]@{os=$summary.os;build=$summary.build;target=$Player;architecture=$arch;download=$summary.officialDownload;install=$summary.install;plugin=$summary.plugin;launch=$summary.launch;
     localInput=$summary.localInput;readback=$summary.sourceProbe;release=$summary.release;block=$summary.block}
    Record 'RESULT' $s
    foreach($p in $script:children){try{if(!$p.HasExited){$null=$p.CloseMainWindow();if(!$p.WaitForExit(1300)){$p.Kill($true)}}}catch{}}
    foreach($r in $script:firewalls){Remove-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue}
}
 -and
        $row.Playback -eq $state -and (!$id -or $row.Id -ceq $id) -and (!$title -or $row.Title -ceq $title))
}
function TryEnableOwnSmtc([Diagnostics.Process]$p) {
    # README's regular QQ Music Settings control only; never edit app config or handle sign-in.
    $found=@{attempted=$false;toggleVisible=$false;enabled=$false;note=$null}
    try {
        $ae=[Windows.Automation.AutomationElement]
        $names=@('系统媒体控制','系统媒体控制(SMTC)','系统媒体控制（SMTC）','启用系统媒体控制','开启系统媒体控制','System media transport controls','Enable system media transport controls')
        $menus=@('主菜单','更多','更多选项','Menu','Options')
        $settings=@('设置','常规设置','Settings','General settings')
        foreach($menuName in $menus) {
            $did=$false
            foreach($w in @(OwnWindows $p.Id)) {
                $e=FindUia $w ($ae::NameProperty) $menuName
                if($e -and !$e.Current.IsOffscreen -and (InvokeUia $e)){$did=$true;break}
            }
            if($did){Start-Sleep -Milliseconds 330;break}
        }
        foreach($label in $settings) {
            foreach($w in @(OwnWindows $p.Id)){
                $entry=FindUia $w ($ae::NameProperty) $label
                if($entry -and !$entry.Current.IsOffscreen -and (InvokeUia $entry)){Start-Sleep -Milliseconds 360;break}
            }
        }
        foreach($w in @(OwnWindows $p.Id)){
            foreach($label in $names){
                $e=FindUia $w ($ae::NameProperty) $label
                $toggle=$null
                if(!$e -or $e.Current.IsOffscreen -or !$e.Current.IsEnabled -or
                    !$e.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern,[ref]$toggle)){continue}
                $found.toggleVisible=$true
                $found.label=$label
                $found.before=[string]$toggle.Current.ToggleState
                if($found.before -eq 'Off'){$found.attempted=$true;$toggle.Toggle();Start-Sleep -Milliseconds 300}
                $found.after=[string]$toggle.Current.ToggleState
                $found.enabled=$found.after -eq 'On'
                return $found
            }
        }
        $found.note='Exact system media control toggle was not independently exposed by the owned QQ UI; no settings changed'
    } catch { $found.note=$_.Exception.Message }
    return $found
}
function PackagedTransport([Diagnostics.Process]$p,$win) {
    $out=[ordered]@{tested=$false;before=$null;paused=$null;resumed=$null;pauseObserved=$false;resumeObserved=$false;buttonId=$null;note=$null}
    $ae=[Windows.Automation.AutomationElement]
    $button=$null
    foreach($id in @('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')){
        $maybe=FindUia $win ($ae::AutomationIdProperty) $id
        if($maybe -and !$maybe.Current.IsOffscreen -and $maybe.Current.IsEnabled -and $maybe.Current.ProcessId -eq $p.Id) {$button=$maybe;$out.buttonId=$id;break}
    }
    if(!$button){$out.note='Packaged card displayed the track; no visible enabled play/pause button was exposed';return $out}
    $probe=RunProbe 'packaged-before' $true
    $out.before=$probe.last
    if(!(SessionMatch $out.before 'Playing')){$out.note='No active, attributable QQ Windows session with the test track before UI action';return $out}
    if(!(InvokeUia $button)){$out.note='Packaged play/pause button did not expose a normal invoke';return $out}
    $out.tested=$true
    $probe=RunProbe 'packaged-after-pause' $true
    $out.paused=$probe.last
    $out.pauseObserved=SessionMatch $out.paused 'Paused' $out.before.Id $out.before.Title
    if($out.pauseObserved -and (InvokeUia $button)){
        $probe=RunProbe 'packaged-after-resume' $true
        $out.resumed=$probe.last
        $out.resumeObserved=SessionMatch $out.resumed 'Playing' $out.before.Id $out.before.Title
    }
    return $out
}
function ReleaseCheck {
    $zip=Join-Path $work 'MelosOfficial.zip'
    Download 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' $zip @('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
    $sha=CheckHash $zip '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
    $dist=Join-Path $work 'release'
    Expand-Archive -LiteralPath $zip -DestinationPath $dist
    $exe=ExploreExe $dist @('AFMediaBar.exe')
    BlockExternal $exe
    $profile=Join-Path $work 'release-profile'
    $null=New-Item -ItemType Directory -Path $profile
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"desktopCard":{"isOpen":true,"lyricsVisible":false,"left":40,"top":40}}}' |
        Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
    $old=$env:AFMEDIABAR_DATA_DIR;try{$env:AFMEDIABAR_DATA_DIR=$profile;$m=StartOwned $exe '--startup'}finally{$env:AFMEDIABAR_DATA_DIR=$old}
    $ae=[Windows.Automation.AutomationElement]
    $until=[DateTime]::UtcNow.AddSeconds(14)
    do {
        $m.Refresh();if($m.HasExited){break}
        foreach($win in @(OwnWindows $m.Id)){
            foreach($line in @('MelosQA-Tone-Alpha','MelosQA-Tone-Beta','MelosQA-Tone-Alpha.wav','MelosQA-Tone-Beta.wav')){
                $x=FindUia $win ($ae::NameProperty) $line
                if($x -and !$x.Current.IsOffscreen){return @{started=$true;titleVisible=$line;transportTested=$false;sha256=$sha}}
            }
        }
        Start-Sleep -Milliseconds 350
    }while([DateTime]::UtcNow -lt $until)
    return @{started=!$m.HasExited;titleVisible=$null;transportTested=$false;sha256=$sha;note='No visible exact fixture title in official desktop card; no UI transport claim'}
}
try {
    Record 'HOST' @{os=$summary.os;build=$summary.build;architecture=$arch;interactive=$summary.interactive;session=$summary.session}
    foreach($id in @('AudioEndpointBuilder','Audiosrv')){try {Start-Service $id}catch {Say ('Audio service blocked: '+$_.Exception.Message)}}
    $summary.audioDevices=@(Get-CimInstance Win32_SoundDevice | Select-Object -ExpandProperty Name)
    $fx=Join-Path $work 'fixture'
    & python (Join-Path $PSScriptRoot '../player-compat/fixture.py') $fx
    if($LASTEXITCODE){throw 'Fixture generation failed'}
    $a=Join-Path $fx 'MelosQA-Tone-Alpha.wav'
    $m3u=Join-Path $fx 'play.m3u8'
    $bin=InstallQq
    # No product harness build unless the actual vendor package was eligible and installed.
    dotnet build qa/player-compat-expanded/ExpandedProbe.csproj -c Release -o (Split-Path -Parent $Probe)
    if($LASTEXITCODE){throw 'Exact V1.4.2 source probe failed to build after installation'}
    BlockExternal $bin
    $pExe=(Resolve-Path -LiteralPath $Probe).Path; BlockExternal $pExe
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $proc=StartOwned $bin (Quote $a)
    $p=KeepPlayer $proc $bin
    if($p.Id -ne $proc.Id){$script:children.Add($p)}
    $summary.launch=@{success=$true;pid=$p.Id;title=$p.MainWindowTitle;processMode=(ProcModes $p);ownedExe=[IO.Path]::GetFileName($bin)}
    Record 'LAUNCHED' $summary.launch
    $summary.localInput=@{method='passed the original tagged synthetic WAV by command line';fixture=$true}
    Start-Sleep -Milliseconds 1200
    $carrier=RunProbe 'initial' $true
    if(!$carrier.engineFixture -and !$carrier.nativeFixture){
        try{$summary.localInput.openFileDialog=OpenNativeFixture $p $a}catch{$summary.localInput.openFileDialog=@{error=$_.Exception.Message}}
    }
    $first=@(AppWindows $p);Start-Sleep -Milliseconds 2100;$second=@(AppWindows $p)
    $summary.renderer=@{first=$first;second=$second;note='actual owned app UIA only; no media state is inferred just from a title'}
    $summary.renderer|ConvertTo-Json -Depth 9|Set-Content -LiteralPath (Join-Path $Evidence 'player-windows.json')
    $baseline=RunProbe 'pre-release' $true
    if($baseline.engineFixture -or $baseline.nativeFixture){ $summary.release=ReleaseCheck }
    else {$summary.release=@{started=$false;note='Source fixture not detected; not counted as a packaged Melos failure without verified source input'}}
    $summary.sourceProbe=RunProbe 'tagged-source'
} catch { $summary.block=$_.Exception.Message; Say ('BLOCKED '+$summary.block) }
finally {
    $summary|ConvertTo-Json -Depth 16|Set-Content -LiteralPath (Join-Path $Evidence 'result.json') -Encoding utf8
    $s=[ordered]@{os=$summary.os;build=$summary.build;target=$Player;architecture=$arch;download=$summary.officialDownload;install=$summary.install;plugin=$summary.plugin;launch=$summary.launch;
     localInput=$summary.localInput;readback=$summary.sourceProbe;release=$summary.release;block=$summary.block}
    Record 'RESULT' $s
    foreach($p in $script:children){try{if(!$p.HasExited){$null=$p.CloseMainWindow();if(!$p.WaitForExit(1300)){$p.Kill($true)}}}catch{}}
    foreach($r in $script:firewalls){Remove-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue}
}
