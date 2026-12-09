param([Parameter(Mandatory)][string]$Evidence,[Parameter(Mandatory)][string]$EndpointEvidence)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REF -cne 'refs/heads/qa/real-playback-endpoint-20261209' -or ![Environment]::UserInteractive){throw 'Disposable Windows QA only'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if(![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or
   ![IO.Path]::GetFullPath($EndpointEvidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Evidence must be runner temp'}
$audio=Join-Path $root 'melos-real-audio-work'
$verified=Get-Content -LiteralPath (Join-Path $EndpointEvidence 'verified-render.json') -Raw|ConvertFrom-Json
if(!$verified.ready -or (!$verified.pcm -and !$verified.clock)){throw 'Independent local WAV render-clock or valid two-tone PCM is mandatory before testing QQ.'}
$work=Join-Path $root ('melos-qq-real-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $work,$Evidence -Force
$script:children=[Collections.Generic.List[Diagnostics.Process]]::new()
$script:firewalls=[Collections.Generic.List[string]]::new()
$script:qq=$null
$summary=[ordered]@{os=[Environment]::OSVersion.VersionString;arch=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString();
    session=(Get-Process -Id $PID).SessionId; endpoint=$verified.selectedRender; officialDownload=$null; install=$null;
    direct=$null; loadedFiles=$null; queue=$null; secondTrackSeparately=$null; releaseSha256=$null; scenarios=@(); cyclesPassed=0; complete=$false; blocker=$null}
function Say([string]$line){Write-Host $line;Add-Content -LiteralPath (Join-Path $Evidence 'real-qq.txt') -Value $line}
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

function OwnedCommand([string]$verb='state') {
    $raw=& dotnet $script:qqProbe "$($script:qq.Id)" $script:qqExe $verb
    if($LASTEXITCODE){throw 'Independent stock Windows clock reader rejected exact QQMusic process.'}
    return ($raw|ConvertFrom-Json)
}
function ObserveOutput([int]$ms=1050) {
    $raw=@(& dotnet (Join-Path $audio 'bin/MelosQaAudioWitness.dll') observe "$ms")
    if($LASTEXITCODE){throw 'Independent real loopback failed mid-experiment'}
    $last=$raw[-1]|ConvertFrom-Json
    if($last.phase -cne 'external PCM readback' -or $last.endpoint -cne $verified.selectedRender){throw 'Different or unknown audio endpoint during playback.'}
    return $last.readback
}
function Typical($pcm,[string]$track,[bool]$playing) {
    if(!$playing){return $pcm.Alpha -eq 0 -and $pcm.Beta -eq 0}
    if($track -ceq 'MelosQA-Tone-Alpha'){return $pcm.Alpha -ge 4 -and $pcm.Beta -eq 0}
    return $pcm.Beta -ge 4 -and $pcm.Alpha -eq 0
}
function ObservePair([string]$track,[bool]$playing,[string]$label) {
    $until=[DateTime]::UtcNow.AddSeconds(8); $a=$null; $b=$null
    do {
        $a=(OwnedCommand).sample
        if($a -and $a.Song -ceq $track -and $a.State -ceq $(if($playing){'Playing'}else{'Paused'})) {break}
        Start-Sleep -Milliseconds 230
    }while([DateTime]::UtcNow -lt $until)
    $initial=$a
    $nativeTrail=@($a)
    if(!$playing){Start-Sleep -Milliseconds 1850; $a=(OwnedCommand).sample; $nativeTrail+=@($a)}
    $pcm=ObserveOutput
    $b=(OwnedCommand).sample
    $nativeTrail+=@($b)
    if(!$playing -and $a -and $b -and $a.State -ceq 'Paused' -and $b.State -ceq 'Paused' -and
       [Math]::Abs($b.RawPosition-$a.RawPosition) -gt 0.1){
        # Preserve early jumps in the log; re-check one bounded settled pair after the source delivered its final update.
        $a=$b
        Start-Sleep -Milliseconds 1450
        $b=(OwnedCommand).sample
        $nativeTrail+=@($b)
    }
    if($playing -and $a -and $b -and $a.Song -ceq $track -and $b.Song -ceq $track -and
       $a.State -ceq 'Playing' -and $b.State -ceq 'Playing' -and $b.RawPosition-$a.RawPosition -lt .30){
        # A newly published title can precede QQ's later genuine playback position. Retain both and sample again.
        $a=$b
        Start-Sleep -Milliseconds 1250
        $b=(OwnedCommand).sample
        $nativeTrail+=@($b)
    }
    $clockDelta=if($a -and $b){[Math]::Round($b.RawPosition-$a.RawPosition,3)}else{$null}
    $same=$a -and $b -and $a.Song -ceq $track -and $b.Song -ceq $track -and
        ($a.State -ceq $(if($playing){'Playing'}else{'Paused'})) -and ($b.State -ceq $(if($playing){'Playing'}else{'Paused'}))
    $clock=if(!$same){$false}elseif($playing){$clockDelta -ge 0.30}else{[Math]::Abs($clockDelta) -lt 0.1}
    $expectedPcm=Typical $pcm $track $playing
    $got=$same -and $(if($verified.pcm){$expectedPcm}else{$clock -and ($playing -or $expectedPcm)})
    $entry=@{ label=$label; title=$track; playbackExpected=$playing; initial=$initial; before=$a; after=$b; nativeSamples=$nativeTrail; nativeRawClockDelta=$clockDelta;
        clockMovedOrHeld=$clock; realPcm=$pcm; pcmMatches=$expectedPcm; priorPcmVerified=$verified.pcm; independentlyProven=$got }
    Record 'QQ_READBACK' $entry
    return $entry
}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class QqQaWindowCapture
{
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window,IntPtr dc,uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window,int flags);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window,out uint pid);
}
'@
function CaptureOwnedQq([Diagnostics.Process]$owned,[string]$name) {
    try {
        Add-Type -AssemblyName System.Drawing.Common
        $raw=@(OwnWindows $owned.Id | Where-Object{
            ($_.Current.Name -match '(?i)QQ音乐|^MelosQA-Tone-') -and $_.Current.NativeWindowHandle -gt 0 -and $_.Current.BoundingRectangle.Height -ge 300
        } | Sort-Object {$_.Current.BoundingRectangle.Width*$_.Current.BoundingRectangle.Height} -Descending)
        if($raw.Count -eq 0){Say 'QQ_ONLY_CAPTURE no native full player window, not claiming a picture';return}
        $el=$raw[0]
        $handle=[IntPtr]$el.Current.NativeWindowHandle
        [uint32]$pidCheck=0
        $null=[QqQaWindowCapture]::GetWindowThreadProcessId($handle,[ref]$pidCheck)
        if($pidCheck -ne $owned.Id){throw 'UIA candidate no longer belongs to verified QQ process'}
        $null=[QqQaWindowCapture]::ShowWindow($handle,9)
        Start-Sleep -Milliseconds 200
        $r=$el.Current.BoundingRectangle
        if($r.IsEmpty -or $r.Width -lt 280 -or $r.Height -lt 145 -or $r.Width -gt 1800 -or $r.Height -gt 1100){throw 'No exact reasonable owned window rectangle'}
        $bmp=[Drawing.Bitmap]::new([int]$r.Width,[int]$r.Height)
        try{
            $g=[Drawing.Graphics]::FromImage($bmp)
            try{
                $dc=$g.GetHdc()
                try {$ok=[QqQaWindowCapture]::PrintWindow($handle,$dc,2)} finally {$g.ReleaseHdc($dc)}
            } finally {$g.Dispose()}
            if(!$ok){throw 'Owned window PrintWindow failed'}
            $jpeg=Join-Path $Evidence ("qq-only-"+$name+".jpg")
            $bmp.Save($jpeg,[Drawing.Imaging.ImageFormat]::Jpeg)
            $b=[Convert]::ToBase64String([IO.File]::ReadAllBytes($jpeg))
            Say "QQ_ONLY_CAPTURE $name from native owned HWND client $($r.Width)x$($r.Height), inspect for blank before using."
            if($b.Length -le 240000) {
                for($i=0;$i -lt $b.Length;$i+=2800){
                    Write-Host ('QQ_FRAME_'+$name+':'+$b.Substring($i,[Math]::Min(2800,$b.Length-$i)))
                }
            }
        }finally{$bmp.Dispose()}
    } catch {Say ('QQ scope capture unavailable: '+$_.Exception.Message)}
}
function PressOriginalQqCard($card,[int]$owner,[string[]]$ids){
    try{
        $id=ClickCard $card $owner $ids
        return @{id=$id; input='native mouse with HWND hit verification'}
    }catch{
        if($summary.arch -ne 'Arm64'){throw}
        $ae=[Windows.Automation.AutomationElement]
        foreach($id in $ids){
            $button=FindUia $card ($ae::AutomationIdProperty) $id
            if($button -and $button.Current.ProcessId -eq $owner -and !$button.Current.IsOffscreen -and (InvokeUia $button)){
                Say "ARM_UIA_INVOKE $id original visible button; native pointer not achieved."
                return @{id=$id; input='standard UI Automation Invoke on the same original owned button; not a mouse pass'}
            }
        }
        throw
    }
}
function PlayVerifiedQqTrialList {
    # Both actual x64 and ARM 22.22 launcher screenshots showed this exact UI, with two known local
    # rows in the "试听列表" left section; the top Play is the playlist-level control, not the bottom per-track control.
    $windows=@(OwnWindows $script:qq.Id | Where-Object {
        $_.Current.Name -match '^MelosQA-Tone-(Alpha|Beta)' -and $_.Current.NativeWindowHandle -gt 0 -and
        [Math]::Abs($_.Current.BoundingRectangle.Width-1049) -le 3 -and
        [Math]::Abs($_.Current.BoundingRectangle.Height-600) -le 3
    })
    if($windows.Count -ne 1){Say 'QQ_LIST_ENTRY exact signed native trial-list window geometry did not qualify';return $false}
    $win=$windows[0]
    $hwnd=[IntPtr]$win.Current.NativeWindowHandle
    $null=[QqQaWindowCapture]::ShowWindow($hwnd,9)
    $null=[MelosOwnedMouse]::SetForegroundWindow($hwnd)
    Start-Sleep -Milliseconds 240
    $r=$win.Current.BoundingRectangle
    if(![MelosOwnedMouse]::Click([int]($r.X+94),[int]($r.Y+398),$script:qq.Id)){return $false}
    Start-Sleep -Milliseconds 245
    CaptureOwnedQq $script:qq 'trial-list-before-play'
    if(![MelosOwnedMouse]::Click([int]($r.X+316),[int]($r.Y+194),$script:qq.Id)){return $false}
    Say 'QQ_TRIAL_LIST_PLAY real pointer at the previously observed original playlist-level Play button; await clock evidence.'
    return $true
}
function AddTracksByNativeDialog([string[]]$paths){
    $ae=[Windows.Automation.AutomationElement]
    $p=$script:qq
    $didInvoke=$false
    foreach($label in @('添加本地歌曲','添加本地文件','打开本地文件','Add local files','Open local file')){
        foreach($w in @(OwnWindows $p.Id)){
            $control=FindUia $w ($ae::NameProperty) $label
            if($control -and !$control.Current.IsOffscreen -and $control.Current.ProcessId -eq $p.Id -and (InvokeUia $control)){
                Say "QQ_NATIVE_LOCAL_ENTRY $label";$didInvoke=$true;break
            }
        }
        if($didInvoke){break}
    }
    if(!$didInvoke){
        Add-Type -AssemblyName System.Windows.Forms
        $p.Refresh()
        if(!$p.MainWindowHandle){return $false}
        $null=[Pod]::SetForegroundWindow($p.MainWindowHandle)
        Start-Sleep -Milliseconds 120
        if([Pod]::GetForegroundWindow() -ne $p.MainWindowHandle){return $false}
        [System.Windows.Forms.SendKeys]::SendWait('^o')
    }
    $until=[DateTime]::UtcNow.AddSeconds(3)
    do {
        foreach($w in @(OwnWindows $p.Id)){
            if($w.Current.ClassName -ne '#32770' -or $w.Current.Name -notmatch '(?i)打开|添加本地|选择文件|Open|Add Local'){continue}
            $edit=FindUia $w ($ae::AutomationIdProperty) '1148'
            $ok=FindUia $w ($ae::AutomationIdProperty) '1'
            $value=$null
            if($edit -and $ok -and $edit.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$value)){
                $value.SetValue(($paths|ForEach-Object {Quote $_}) -join ' ')
                $success=InvokeUia $ok
                if($success){Say 'QQ_OPEN: original file chooser accepted exact two synthetic paths; queue still must be checked.'}
                return $success
            }
        }
        Start-Sleep -Milliseconds 180
    }while([DateTime]::UtcNow -lt $until)
    return $false
}
function StartRelease {
    $zip=Join-Path $work 'MelosOfficial.zip'; $dist=Join-Path $work 'release'
    Download 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' $zip @('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
    $summary.releaseSha256=CheckHash $zip '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
    Expand-Archive -LiteralPath $zip -DestinationPath $dist
    $exe=ExploreExe $dist @('AFMediaBar.exe')
    BlockExternal $exe
    $conf=Join-Path $work 'melos-profile'; $null=New-Item -ItemType Directory $conf -Force
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"desktopCard":{"isOpen":true,"lyricsVisible":false,"left":40,"top":40}}}' |
        Set-Content -LiteralPath (Join-Path $conf 'settings.json') -Encoding utf8
    $original=$env:AFMEDIABAR_DATA_DIR
    try{$env:AFMEDIABAR_DATA_DIR=$conf;return (StartOwned $exe '--startup')}finally{$env:AFMEDIABAR_DATA_DIR=$original}
}
try {
    $a='MelosQA-Tone-Alpha';$b='MelosQA-Tone-Beta'
    $paths=@((Join-Path $audio "wav/$a.wav"),(Join-Path $audio "wav/$b.wav"))
    foreach($path in $paths){if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw 'Local known-good fixture missing'}}
    $dest=Join-Path $work 'native-qq-readback'
    dotnet build 'qa/real-playback-endpoint/QqClock/QqClock.csproj' -c Release -o $dest
    if($LASTEXITCODE){throw 'Independent stock session reader did not compile'}
    $script:qqProbe=Join-Path $dest 'MelosQaNativeQqClock.dll'
    $script:qqExe=InstallQq
    BlockExternal $script:qqExe
    $process=StartOwned $script:qqExe (($paths|ForEach-Object {Quote $_}) -join ' ')
    $script:qq=KeepPlayer $process $script:qqExe
    if($script:qq.Id -ne $process.Id){$script:children.Add($script:qq)}
    Record 'QQ_PROCESS' @{pid=$script:qq.Id; title=$script:qq.MainWindowTitle; architectures=(ProcModes $script:qq)}
    Start-Sleep -Milliseconds 1500
    $status=(OwnedCommand).sample
    if(!$status){
        $null=StartOwned $script:qqExe (Quote $paths[0])
        Start-Sleep -Milliseconds 1100
        $status=(OwnedCommand).sample
    }
    $summary.loadedFiles=@{ declared='initial native path arguments, then independently observed separate per-file open to append the actual trial list'; firstSourceState=$status }
    if(!$status){throw 'No attributed exact synthetically tagged local track in the unique signed official QQMusic.exe Windows session.'}
    if($status.State -ne 'Playing'){Record 'QQ_NATIVE_PLAY_ONLY' (OwnedCommand play)}
    $summary.direct=ObservePair $status.Song $true 'official QQ positive control'
    if(!$summary.direct.independentlyProven){throw 'Tencent QQ Music never established independent playback (the native state and PCM/clock did not qualify) even after the positive endpoint gate. Do not attribute this to Melos.'}
    Say ('QQ_DIRECT_PLAYBACK_PASS '+$status.Song+' PCM='+(Typical $summary.direct.realPcm $status.Song $true)+' clock='+$summary.direct.clockMovedOrHeld)

    # Observed on the actual signed QQ window: one two-argument invocation left the trial list at one song;
    # opening the two files separately appended both targets to that original local list.
    if($status.Song -cne $a){
        $null=StartOwned $script:qqExe (Quote $paths[0])
        if(!(ObservePair $a $true 'official separate Alpha').independentlyProven){throw 'Alpha separate file route did not establish playback.'}
    }
    $null=StartOwned $script:qqExe (Quote $paths[1])
    $summary.secondTrackSeparately=ObservePair $b $true 'official separate Beta appended to trial list'
    CaptureOwnedQq $script:qq 'two-local-tracks'
    if($summary.secondTrackSeparately.independentlyProven){
        Say 'QQ_TWO_FILES_POSITIVE: separately opened exact Alpha/Beta files; native Next and Previous still must prove the real active queue.'
        $null=StartOwned $script:qqExe (Quote $paths[0])
        $alphaAgain=ObservePair $a $true 'official selects Alpha again after adding Beta'
        if($alphaAgain.independentlyProven -and $alphaAgain.after.CanNext){
            Record 'QQ_NATIVE_NEXT_TWO_LOCAL_FILES' (OwnedCommand next)
            $paired=ObservePair $b $true 'official QQ native Next from Alpha to distinct Beta'
            if($paired.independentlyProven -and $paired.after.CanPrevious){
                Record 'QQ_NATIVE_PREVIOUS_TWO_LOCAL_FILES' (OwnedCommand previous)
                $prior=ObservePair $a $true 'official QQ native Previous from Beta to distinct Alpha'
                if(!$prior.independentlyProven){
                    # Some traditional players restart the current track on one Previous when its current-time threshold has elapsed.
                    $row=(OwnedCommand).sample
                    if($row -and $row.Song -ceq $b -and $row.CanPrevious){
                        Record 'QQ_NATIVE_PREVIOUS_SECOND_PRESS' (OwnedCommand previous)
                        $prior=ObservePair $a $true 'official QQ second Previous, after checking first did not change title'
                    }
                }
                $summary.queue=@{twoTrack=$prior.independentlyProven; nativeNext=$paired; nativePrevious=$prior }
            }else { $summary.queue=@{twoTrack=$false; nativeNext=$paired; note='native Next remained on the previous title'} }
        }
    }
    if($summary.secondTrackSeparately.independentlyProven -and (!$summary.queue -or !$summary.queue.twoTrack) -and (PlayVerifiedQqTrialList)){
        $row=(OwnedCommand).sample
        if($row -and $row.Song -ceq $b -and $row.CanPrevious){
            Record 'QQ_NATIVE_LIST_PREVIOUS' (OwnedCommand previous)
        }
        $alphaAgain=ObservePair $a $true 'official normal trial list Play'
        if($alphaAgain.independentlyProven -and $alphaAgain.after.CanNext){
            Record 'QQ_NATIVE_LIST_NEXT' (OwnedCommand next)
            $paired=ObservePair $b $true 'official trial list Next Alpha to Beta'
            if($paired.independentlyProven -and $paired.after.CanPrevious){
                Record 'QQ_NATIVE_LIST_PREVIOUS' (OwnedCommand previous)
                $prior=ObservePair $a $true 'official trial list Previous Beta to Alpha'
                $summary.queue=@{twoTrack=$prior.independentlyProven; nativeNext=$paired; nativePrevious=$prior; entry='original trial list Play' }
            }
        }
    }
    if(!$summary.queue){$summary.queue=@{twoTrack=$false;note='No independently proven ordered two-song queue; do not count skips'}}
    $stagedNative=(OwnedCommand).sample
    if(!$stagedNative -or $stagedNative.Song -cne $a){
        $null=StartOwned $script:qqExe (Quote $paths[0])
        if(!(ObservePair $a $true 'restore Alpha before official packaged card').independentlyProven){throw 'Could not restore proven Alpha path.'}
        $summary.queue.twoTrack=$false
    }
    $melos=StartRelease
    $null=FindCard $melos.Id $a
    $before=(OwnedCommand).sample
    if(!$before){throw 'No attributed native source after preparing the unmodified card.'}
    if($before.State -eq 'Playing'){Record 'QQ_NATIVE_PAUSE_TO_PREPARE' (OwnedCommand pause)}
    $staging=ObservePair $a $false 'QQ direct pause staging'
    if(!$staging.independentlyProven){throw 'Cannot establish independent real paused staging without Melos; stop.'}
    $plans=@(
       @{name='Play';from=$a;to=$a;playing=$True;ids=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')},
       @{name='Pause';from=$a;to=$a;playing=$False;ids=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')},
       @{name='Resume';from=$a;to=$a;playing=$True;ids=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')}
    )
    if($summary.queue.twoTrack){
      $plans+=@(
        @{name='Next';from=$a;to=$b;playing=$True;ids=@('NextButton','WideNextButton','SquareNextButton','BarNextButton')},
        @{name='Previous';from=$b;to=$a;playing=$True;ids=@('PreviousButton','PrevButton','WidePrevButton','SquarePrevButton','BarPrevButton')}
      )
    }
    $rounds=if($summary.queue.twoTrack){2}else{1}
    for($round=1;$round -le $rounds;$round++){
        if($round -gt 1){
            Record 'QQ_SECOND_CYCLE_NATIVE_SETUP_PAUSE' (OwnedCommand pause)
            $rest=ObservePair $a $false 'second genuine cycle starts from a new confirmed original QQ pause'
            if(!$rest.independentlyProven){throw 'First cycle preserved; no trustworthy paused start for the second.'}
        }
        foreach($plan in $plans){
            $card=FindCard $melos.Id $plan.from
            $pressed=PressOriginalQqCard $card $melos.Id $plan.ids
            $r=ObservePair $plan.to $plan.playing ('official Melos '+$plan.name)
            $summary.scenarios+=@(@{cycle=$round;step=$plan.name;nativeButton=$pressed;result=$r})
            if(!$r.independentlyProven){throw ('Could not verify '+$plan.name+' in cycle '+$round+' with real QQ raw readback.')}
        }
        $summary.cyclesPassed++
        Say "QQ_TRANSPORT_CYCLE_CONFIRMED $round $($plans.Count) original button steps"
    }
    $summary.complete=$summary.queue.twoTrack -and $summary.cyclesPassed -eq 2 -and $summary.scenarios.Count -eq 10
    if($summary.complete){Say 'QQ_TRANSPORT_REPEAT_PASS two real cycles of Play → Pause → Resume → Next → Previous through the original packaged card, independent Tencent clock, no sound claim.'}
    else{Say 'QQ_THREE_CONTROLS_ONLY: Play/Pause/Resume verified. Ordered two-track transport unverified.'}
} catch {
    $summary.blocker=$_.Exception.Message
    Say ('QQ_UNVERIFIED '+$summary.blocker)
} finally {
    if($script:children.Count -gt 0 -and $script:qq){
        try {Record 'QQ_OWNED_UIA_LABELS' (AppWindows $script:qq)}catch{}
    }
    $summary|ConvertTo-Json -Depth 14|Set-Content -LiteralPath (Join-Path $Evidence 'real-qq.json') -Encoding utf8
    foreach($p in $script:children){try{if(!$p.HasExited){$null=$p.CloseMainWindow();if(!$p.WaitForExit(1200)){$p.Kill($true)}}}catch{}}
    foreach($r in $script:firewalls){Remove-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue}
}
exit 0
