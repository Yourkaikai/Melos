param(
    [Parameter(Mandatory)][ValidateSet('kugou','kuwo')][string]$Player,
    [Parameter(Mandatory)][string]$Probe,
    [Parameter(Mandatory)][string]$Evidence
)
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
function AwaitResult([Diagnostics.Process]$child,[int]$seconds) {
    if (!$child.WaitForExit($seconds*1000)) { throw "Owned process $($child.Id) timed out after $seconds seconds" }
    $child.Refresh()
    if ($child.ExitCode -ne 0) { throw "Owned process $($child.Id) returned $($child.ExitCode)" }
}
function ResolveProgram([string[]]$paths) {
    foreach($file in $paths) { if (Test-Path -LiteralPath $file -PathType Leaf) { return $file } }
    throw ('Installer run did not produce expected program: '+($paths -join ', '))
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
function CheckSignatureOrDigest([string]$file,[string]$wantSha,[string]$publisherRegex) {
    $signature=Sign $file
    $hash=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
    if($wantSha){ $null=CheckHash $file $wantSha }
    elseif($publisherRegex -and ($signature.status -ne 'Valid' -or $signature.publisher -notmatch $publisherRegex)) {
        throw "Verified publisher signature required for unpinned file $([IO.Path]::GetFileName($file)); $($signature.status)"
    }
    return @{sha256=$hash;authenticode=$signature;pinnedDigest=[bool]$wantSha}
}
function BlockExternal([string]$file) {
    $rule='Melos expanded QA offline '+[guid]::NewGuid().ToString('N')
    $null=New-NetFirewallRule -DisplayName $rule -Direction Outbound -Program $file -Profile Any -Action Block
    $script:firewalls.Add($rule)
}
function Isolate7Zip([string]$archive,[string]$target) {
    $seven=(Get-Command '7z.exe' -ErrorAction SilentlyContinue)
    $path=if($seven){$seven.Source}else{Join-Path $env:ProgramFiles '7-Zip\7z.exe'}
    if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw 'Hosted image has no 7-Zip to extract the official installer payload'}
    & $path x "-o$target" -y $archive | Out-String | Write-Host
    if($LASTEXITCODE){throw "Official archive extraction failed ($LASTEXITCODE)"}
}
function ExploreExe([string]$target,[string[]]$names) {
    $all=@(Get-ChildItem -LiteralPath $target -Recurse -File | Where-Object {$_.Name -in $names} | Sort-Object FullName)
    if($all.Count -lt 1){throw ('Verified official package did not produce app '+($names -join ', '))}
    return $all[0].FullName
}
function BrowserGetOriginal([string]$officialUri,[string]$out) {
    $pf86=[Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    $edge=ResolveProgram @((Join-Path $pf86 'Microsoft\Edge\Application\msedge.exe'),(Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe'))
    $edgeSignature=Sign $edge
    if($edgeSignature.status -ne 'Valid' -or $edgeSignature.publisher -notmatch '(?i)Microsoft'){throw 'Expected the original Edge already installed on the ephemeral host'}
    $profile=Join-Path $work 'vendor-edge-profile'
    $downloads=Join-Path $work 'vendor-downloads'
    $null=New-Item -ItemType Directory -Path $downloads
    $browser=StartOwned $edge ('--headless=new --disable-extensions --no-first-run --no-default-browser-check --remote-debugging-port=0 --user-data-dir='+(Quote $profile)+' '+(Quote $officialUri))
    & node (Join-Path $PSScriptRoot 'vendor-win-download.mjs') $profile $Player $out $downloads | Tee-Object -FilePath (Join-Path $Evidence 'official-download-click.ndjson') | Out-Host
    if($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $out -PathType Leaf)){throw 'Actual official Windows download did not complete; see click trace'}
    if(!$browser.HasExited){$browser.Kill($true);$null=$browser.WaitForExit(3000)}
}

function InstallCurrent {
    $package=Join-Path $work 'vendor-setup.exe'
    $dest=Join-Path $work 'official-payload'
    $official=switch($Player) {
        'qq' {@{page='https://y.qq.com/download/download.html';url='https://dldir1.qq.com/music/clntupate/QQMusicSetup.exe';
                hosts=@('.qq.com');publisher='(?i)Tencent|腾讯';exe=@('QQMusic.exe')}}
        'netease' {@{page='https://music.163.com/#/download';url='https://d8.music.126.net/dmusic2/NeteaseCloudMusic_Music_official_3.1.38.205386_64.exe';
                hosts=@('.music.126.net','.163.com');publisher='(?i)NetEase|网易|Cloud.?Music';exe=@('cloudmusic.exe')}}
        'kugou' {@{page='https://download.kugou.com/pc.html';url='https://download.kugou.com/dl/kugou_pc';
                hosts=@('.kugou.com','.kgimg.com','pcpackagebssdlbigapk.cosama.cn');publisher='(?i)KuGou|酷狗';exe=@('KuGou.exe','KuGouMusic.exe','KGMusic.exe')}}
        'kuwo' {@{page='https://www.kuwo.cn/static/page/downloadPage/index.html';url='https://down.kuwo.cn/mbox/kwmusic_web_6.exe';
                hosts=@('.kuwo.cn');publisher='(?i)KuWo|酷我';exe=@('KwMusic.exe')}}
        'soda' {@{page='https://www.qishui.com/download';url='https://lf-luna-release.qishui.com/obj/luna-release/3.9.0/573639681/SodaMusic-v3.9.0-official-win32_x64.exe';
                hosts=@('.qishui.com','.douyin.com');publisher='(?i)Douyin|ByteDance|抖音|字节';exe=@('SodaMusic.exe','SodaMusicLauncher.exe')}}
        'bodian' {@{page='https://bodian.kuwo.cn/';url='https://down.kuwo.cn/bodian/bodianpc/BoDian_1.0.0.0_W1.exe';
                hosts=@('.kuwo.cn');publisher='(?i)KuWo|BoDian|酷我|波点';exe=@('bodian_pc.exe','bodian.exe')}}
        'spotify' {@{page='https://www.spotify.com/us/download/windows/';url='https://download.scdn.co/SpotifySetup.exe';
                hosts=@('download.scdn.co','.spotify.com','.spotifycdn.com');publisher='(?i)Spotify';exe=@('Spotify.exe')}}
    }
    $summary.officialDownload=@{page=$official.page;source=$official.page;route='browser clicked the official Windows control';stage='vendor HTTPS requested'}
    Record 'REQUESTED_ORIGIN' $summary.officialDownload
    if($Player -eq 'kuwo'){BrowserGetOriginal $official.page $package}
    else{
        # This exact host was observed as the official HTTPS site’s redirect. Same download
        # entry, not an independent mirror; a valid matching manufacturer signature is mandatory.
        Download $official.url $package $official.hosts
    }
    $summary.officialDownload.stage='downloaded; signature not yet checked'
    $proof=CheckSignatureOrDigest $package '' $official.publisher
    $summary.officialDownload=@{page=$official.page;source=$official.page;route='browser clicked the official Windows control';stage='verified vendor Authenticode';verification=$proof;
        packageVersion=(Get-Item -LiteralPath $package).VersionInfo.ProductVersion}
    Record 'VERIFIED_ORIGIN' $summary.officialDownload
    $summary.install=@{kind='not executed';success=$false;candidate=$official.exe}
    $bin=$null
    if($Player -eq 'spotify'){
        # The official standalone bootstrapper has no bundled alternate product. It can fetch signed files
        # from Spotify during installation. No credentials, default-app modifications, or third-party installers.
        $p=StartOwned $package '/silent';AwaitResult $p 100
        $bin=ResolveProgram @((Join-Path $env:APPDATA 'Spotify\Spotify.exe'),(Join-Path $env:LOCALAPPDATA 'Spotify\Spotify.exe'),(Join-Path $env:ProgramFiles 'Spotify\Spotify.exe'))
        $null=CheckSignatureOrDigest $bin '' '(?i)Spotify'
        $kind='official signed Spotify bootstrap installation (no login)'
    }else{
        # Avoid unattended defaults/advertising offers in regional commercial installers:
        # open the vendor-signed archive without executing installer scripts or registering options.
        Isolate7Zip $package $dest
        try { $bin=ExploreExe $dest $official.exe }
        catch {
            $seven=Get-Command '7z.exe' -ErrorAction SilentlyContinue
            $tool=if($seven){$seven.Source}else{Join-Path $env:ProgramFiles '7-Zip\7z.exe'}
            $inner=@(Get-ChildItem -LiteralPath $dest -Recurse -File |
                Where-Object {$_.Extension -in @('.7z','.zip') -and $_.Length -gt 30000000} | Sort-Object Length -Descending | Select-Object -First 2)
            foreach($part in $inner){
                $out=Join-Path $dest ('inner-'+[guid]::NewGuid().ToString('N').Substring(0,8))
                & $tool x "-o$out" -y $part.FullName | Out-String | Write-Host
                if($LASTEXITCODE -eq 0){
                    try{$bin=ExploreExe $out $official.exe;break}catch{}
                }
            }
            if(!$bin){throw 'Verified package, but the original standalone client payload was not available without running uninspected add-on or install steps'}
        }
        $kind='verified original app payload extracted; installer scripts and optional additions never run'
    }
    $iv=(Get-Item -LiteralPath $bin).VersionInfo
    $summary.install=@{kind=$kind;file=[IO.Path]::GetFileName($bin);appVersion=$iv.ProductVersion;fileVersion=$iv.FileVersion;
        peArchitecture=(PeMachine $bin);authenticode=(Sign $bin);success=$true}
    Record 'APP' $summary.install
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
function LocalPort {
    $t=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    try{$t.Start();return ([Net.IPEndPoint]$t.LocalEndpoint).Port}finally{$t.Stop()}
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
    return $outputs.ToArray()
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
    $bin=InstallCurrent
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
    foreach($w in $second){Record 'WINDOW_DETAIL' @{title=$w.title;keyLabels=@($w.labels | Where-Object {$_ -match 'MelosQA|play|audio|error|device|login|agreement|file|setup|output|scan|permission|[0-9]:[0-9]{2}|加载|错误|登录|许可|打开'} | Select-Object -First 14)}}
    $summary.sourceProbe=RunProbe 'tagged-source'
    if($summary.sourceProbe.engineFixture -or $summary.sourceProbe.nativeFixture){ $summary.release=ReleaseCheck }
    else {$summary.release=@{started=$false;note='Source fixture not detected; not counted as a packaged Melos failure without verified source input'}}
} catch { $summary.block=$_.Exception.Message; Say ('BLOCKED '+$summary.block) }
finally {
    $summary|ConvertTo-Json -Depth 16|Set-Content -LiteralPath (Join-Path $Evidence 'result.json') -Encoding utf8
    $s=[ordered]@{os=$summary.os;build=$summary.build;target=$Player;architecture=$arch;download=$summary.officialDownload;install=$summary.install;plugin=$summary.plugin;launch=$summary.launch;
     localInput=$summary.localInput;readback=$summary.sourceProbe;release=$summary.release;block=$summary.block}
    Record 'RESULT' $s
    foreach($p in $script:children){try{if(!$p.HasExited){$null=$p.CloseMainWindow();if(!$p.WaitForExit(1300)){$p.Kill($true)}}}catch{}}
    foreach($r in $script:firewalls){Remove-NetFirewallRule -DisplayName $r -ErrorAction SilentlyContinue}
}
