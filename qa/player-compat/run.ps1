param(
    [Parameter(Mandatory)][ValidateSet('aimp','aimp-ab','foobar','vlc','edge','chrome','brave','musicplayer2')][string]$Player,
    [Parameter(Mandatory)][string]$Probe,
    [Parameter(Mandatory)][string]$Evidence
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$productKey=if($Player -eq 'aimp-ab'){'aimp'}else{$Player}
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'Run this harness only on an isolated GitHub-hosted Windows VM.'
}
$evidenceFull=[IO.Path]::GetFullPath($Evidence)
$tmpFull=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if (!$evidenceFull.StartsWith($tmpFull+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence path must be in runner temp' }
New-Item -ItemType Directory -Force -Path $Evidence|Out-Null
$work=Join-Path $env:RUNNER_TEMP ("melos-player-"+$Player+"-"+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work|Out-Null
$os=Get-CimInstance Win32_OperatingSystem
$summary=[ordered]@{
    product='Melos V1.4.2'; revision='87de4b108e848b898929a6796325bde43242093b'; target=$Player
    os=$os.Caption; osBuild=$os.BuildNumber; cpuArchitecture=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    shellArchitecture=[Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
    userInteractive=[Environment]::UserInteractive; session=(Get-Process -Id $PID).SessionId
    install=$null; launch=$null; fixture=$null; sourceProbe=$null; aimpComparison=$null; releaseStartup=$null; foobarNullOutputTrial=$null; musicPlayer2Favorite=$null; musicPlayer2Initial=$null; musicPlayer2HostEvidence=$null; error=$null
}
$script:children=[Collections.Generic.List[Diagnostics.Process]]::new()
$script:firewalls=[Collections.Generic.List[string]]::new()
function Say([string]$text) { Write-Host $text; Add-Content -LiteralPath (Join-Path $Evidence 'run.txt') -Value $text }
function Quote([string]$value) { '"'+$value+'"' }
function Download([uri]$uri,[string]$dest,[string[]]$allowed) {
    $handler=[Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect=$false
    $http=[Net.Http.HttpClient]::new($handler); $http.Timeout=[TimeSpan]::FromSeconds(75)
    $http.DefaultRequestHeaders.UserAgent.ParseAdd('Melos-Player-Compatibility-CI/1.0')
    try {
        for($n=0; $n -lt 6; $n++) {
            if ($uri.Scheme -ne 'https' -or $uri.UserInfo -or $uri.Port -ne 443 -or $uri.DnsSafeHost -notin $allowed) {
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
function InstallPlayer {
    $ChromeProgramX86=[Environment]::GetEnvironmentVariable("ProgramFiles(x86)")
    $pkg=Join-Path $work "$Player-setup.exe"
    $dest=Join-Path $work "$Player-app"
    switch ($productKey) {
        'foobar' {
            $website='https://www.foobar2000.org/windows'
            Download 'https://www.foobar2000.org/files/foobar2000-x64_v2.26.3.exe' $pkg @('www.foobar2000.org','foobar2000.org')
            $hash=CheckHash $pkg 'B8A92891013D3AF81EE7B51393E85E963DC099E7E4958F8CF392BFA252425183'
            $signature=Sign $pkg
            $ci=StartOwned $pkg "/S /D=$dest"; AwaitResult $ci 120
            $exe=ResolveProgram @((Join-Path $dest 'foobar2000.exe'),"$env:ProgramFiles\foobar2000\foobar2000.exe")
            $kind='official x64 installer (standard install; no component added)'
        }
        'aimp' {
            $website='https://aimp.ru/?do=download&os=desktop'
            Download 'https://aimp.ru/?do=download.file&id=3' $pkg @('aimp.ru','www.aimp.ru')
            $hash=CheckHash $pkg '715b781bd09e08c059ce0495a3a3f2ba540f35168c95cc1ec928f93340140e4b'
            $signature=Sign $pkg
            $ci=StartOwned $pkg ('/AUTO='+ (Quote $dest)+' /SILENT'); AwaitResult $ci 120
            $exe=ResolveProgram @((Join-Path $dest 'AIMP.exe'),"$env:ProgramFiles\AIMP\AIMP.exe")
            $kind='official x64 installer (standard install; native Remote API, no component added)'
        }
        'vlc' {
            $website='https://get.videolan.org/vlc/3.0.23/win64/vlc-3.0.23-win64.exe'
            $allowed=@('download.videolan.org','downloads.videolan.org','get.videolan.org','ftp.videolan.org')
            $errorDetails=[Collections.Generic.List[string]]::new()
            $hash=$null; $exe=$null; $signature=$null; $kind=$null
            $official=@(
                'https://ftp.videolan.org/pub/videolan/vlc/3.0.23/win64/',
                'https://download.videolan.org/pub/videolan/vlc/3.0.23/win64/',
                'https://downloads.videolan.org/vlc/3.0.23/win64/'
            )
            foreach($extension in @('exe','zip')) {
                foreach($origin in $official) {
                    try {
                        $pkg=Join-Path $work "vlc-3.0.23-win64.$extension"
                        Download ($origin+"vlc-3.0.23-win64.$extension") $pkg $allowed
                        if($extension -eq 'exe') {
                            $hash=CheckHash $pkg '20ad191348684b470ddc4e05204316f3d8e39655f412b3e392a0eef97639daaf'
                            $signature=Sign $pkg
                            $ci=StartOwned $pkg "/S /D=$dest"; AwaitResult $ci 120
                            $exe=ResolveProgram @((Join-Path $dest 'vlc.exe'),"$env:ProgramFiles\VideoLAN\VLC\vlc.exe")
                            $kind='official x64 installer (standard Qt GUI, no SMTC extension added)'
                        } else {
                            $hash=CheckHash $pkg '992d19dbd0b8a7cde9167d2f7780b1ef6f92acc8a71acfa736101a21f35181e1'
                            Expand-Archive -LiteralPath $pkg -DestinationPath $dest
                            $exe=ResolveProgram @((Join-Path $dest 'vlc-3.0.23\vlc.exe'))
                            $signature=Sign $exe
                            $kind='official verified x64 portable ZIP (not a standard install; no SMTC extension added)'
                        }
                    } catch {
                        $errorDetails.Add( ([uri]$origin).DnsSafeHost+'/'+$extension+': '+$_.Exception.Message )
                        Say ($errorDetails[-1])
                    }
                    if($exe) { break }
                }
                if($exe) { break }
            }
            if (!$exe) { throw ('No verified official VideoLAN-origin package available. '+($errorDetails -join '; ')) }
        }
        'musicplayer2' {
            $website='https://github.com/zhongyang219/MusicPlayer2/releases/tag/V2.78'
            $zip=Join-Path $work 'MusicPlayer2_V2.78_x64.zip'
            Download 'https://github.com/zhongyang219/MusicPlayer2/releases/download/V2.78/MusicPlayer2_V2.78_x64.zip' $zip @('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
            $hash=CheckHash $zip '195fa94c281f95b50658875f604e23852ed7559bae966fb9136df7f5226df839'
            Expand-Archive -LiteralPath $zip -DestinationPath $dest
            $candidates=@(Get-ChildItem -LiteralPath $dest -Filter MusicPlayer2.exe -Recurse -File)
            if($candidates.Count -ne 1) { throw 'Official MusicPlayer2 portable ZIP did not contain one executable' }
            $exe=$candidates[0].FullName
            $signature=Sign $exe
            $kind='official upstream GitHub portable x64 package V2.78, pinned ZIP hash; built-in FFmpeg/SDL core with scoped dummy audio sink (not the stock BASS/physical audio path)'
            $programDirectory=Split-Path -Parent $exe
            # Use the publisher-documented portable setting; the actual app creates the favourite playlist.
            @('[config]','portable_mode=1') | Set-Content -LiteralPath (Join-Path $programDirectory 'global_cfg.ini') -Encoding ascii
            @('[config]','use_media_trans_control=1','use_ffmpeg=1','use_mci=0','ffmpeg_core_enable_WASAPI=0') | Set-Content -LiteralPath (Join-Path $programDirectory 'config.ini') -Encoding ascii
        }
        'edge' {
            $website='https://www.microsoft.com/edge'
            $exe=ResolveProgram @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe","$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe")
            $signature=Sign $exe
            if ($signature.status -ne 'Valid' -or $signature.publisher -notmatch 'Microsoft Corporation') { throw 'Runner Edge publisher could not be verified' }
            $hash=(Get-FileHash -LiteralPath $exe).Hash
            $kind='preinstalled signed Windows runner Edge; fresh empty profile'
        }
        'brave' {
            $website='https://github.com/brave/brave-browser/releases/tag/v1.100.62'
            if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') {
                $asset='BraveBrowserStandaloneSilentSetupArm64.exe'
                $sha='ecd6cf53b3d778df133c853a2a9d4b767708b74118e0b0ed9d4fddc21240bd56'
            } else {
                $asset='BraveBrowserStandaloneSilentSetup.exe'
                $sha='0714ed0c3d0476a9eb5ebc46acde5b31c0bcec997d59d5a941af850712adf705'
            }
            Download "https://github.com/brave/brave-browser/releases/download/v1.100.62/$asset" $pkg @('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
            $hash=CheckHash $pkg $sha
            $signature=Sign $pkg
            if($signature.status -ne 'Valid' -or $signature.publisher -notmatch 'Brave Software') {throw 'Official Brave installer publisher could not be verified'}
            $setup=StartOwned $pkg '--do-not-launch-chrome'
            AwaitResult $setup 150
            $exe=ResolveProgram @("$env:LOCALAPPDATA\BraveSoftware\Brave-Browser\Application\brave.exe","$env:ProgramFiles\BraveSoftware\Brave-Browser\Application\brave.exe","$ChromeProgramX86\BraveSoftware\Brave-Browser\Application\brave.exe")
            if(!(Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.EndsWith('.62')) {throw 'Unexpected installed Brave version'}
            $programSigner=Sign $exe
            if($programSigner.status -ne 'Valid' -or $programSigner.publisher -notmatch 'Brave Software') {throw 'Installed Brave publisher could not be verified'}
            $kind='publisher-signed pinned v1.100.62 official standalone installation with new local profile'
        }
        'chrome' {
            $website='https://www.google.com/chrome/'
            $exe=ResolveProgram @("$env:ProgramFiles\Google\Chrome\Application\chrome.exe","$ChromeProgramX86\Google\Chrome\Application\chrome.exe")
            $signature=Sign $exe
            if ($signature.status -ne 'Valid' -or $signature.publisher -notmatch 'Google LLC') { throw 'Runner Chrome publisher could not be verified' }
            $hash=(Get-FileHash -LiteralPath $exe).Hash
            $kind='preinstalled signed Windows runner Chrome; fresh empty profile'
        }
    }
    $info=(Get-Item -LiteralPath $exe).VersionInfo
    $summary.install=@{ path=$exe; fileVersion=$info.FileVersion; productVersion=$info.ProductVersion
        kind=$kind; verification=$signature; observedBinaryOrPinnedPackageSha256=$hash; officialPage=$website; peArchitecture=(PeMachine $exe) }
    Say "READY $Player $($info.ProductVersion) ($kind)"
    return $exe
}
function BlockExternal([string]$file) {
    # Only our test executable paths. Synthetic metadata must not be sent to online artwork endpoints.
    $name= 'Melos Player QA offline '+[guid]::NewGuid().ToString('N')
    $null=New-NetFirewallRule -DisplayName $name -Direction Outbound -Program $file -Profile Any -Action Block
    $script:firewalls.Add($name)
}
function AcceptFoobarAppearance([int]$ownedId) {
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $ae=[Windows.Automation.AutomationElement]
    $childScope=[Windows.Automation.TreeScope]::Children
    $desc=[Windows.Automation.TreeScope]::Descendants
    $own=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,$ownedId)
    $name=[Windows.Automation.PropertyCondition]::new($ae::NameProperty,'OK')
    foreach ($w in $ae::RootElement.FindAll($childScope,$own)) {
        if ($w.Current.Name -notmatch '^Quick Appearance Setup') { continue }
        $button=$w.FindFirst($desc,$name)
        if ($null -ne $button) {
            $action=$null
            if ($button.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$action)) {
                $action.Invoke(); Say 'Default foobar2000 appearance dialog completed through its own OK button.'
            }
        }
    }
}
function LocalPort {
    $lk=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $lk.Start()
    try { return $lk.LocalEndpoint.Port } finally { $lk.Stop() }
}
function VlcTime([int]$port) {
    $conn=[Net.Sockets.TcpClient]::new()
    try {
        $conn.Connect([Net.IPAddress]::Loopback,$port)
        $s=$conn.GetStream()
        $payload=[Text.Encoding]::ASCII.GetBytes("get_time`r`n")
        $s.Write($payload,0,$payload.Length)
        Start-Sleep -Milliseconds 650
        $all=[Text.StringBuilder]::new(); $buf=[byte[]]::new(2048)
        while($s.DataAvailable) { $n=$s.Read($buf,0,$buf.Length); if($n -le 0){break}; $null=$all.Append([Text.Encoding]::ASCII.GetString($buf,0,$n)) }
        $all.ToString()|Add-Content -LiteralPath (Join-Path $Evidence 'vlc-local-rc.txt')
        $m=[regex]::Match($all.ToString(),'(?m)(?:^|>\s*)([0-9]+)\s*$')
        if($m.Success) { return [int]$m.Groups[1].Value }
    } finally { $conn.Dispose() }
}
function ObserveVlc([int]$port) {
    try {
        $first=VlcTime $port; Start-Sleep -Seconds 2; $last=VlcTime $port
        return @{ first=$first; last=$last; fixturePlayback=($null -ne $first -and $null -ne $last -and $last -gt $first)
            path='VLC documented local RC get_time; not SMTC' }
    } catch { return @{ fixturePlayback=$false; path='VLC RC inconclusive'; error=$_.Exception.GetType().Name } }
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
function ObserveFoobarWindows([int]$ownedId) {
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $notes=@(OwnWindows $ownedId | ForEach-Object {
        $w=$_
        $tail=@($w.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition) |
            ForEach-Object {$_.Current.Name} | Where-Object {$_ -and $_ -match 'Error|Output|Device|Playback|MelosQA|Unrecoverable'} |
            Select-Object -Unique -First 18)
        @{title=$w.Current.Name; text=$tail}
    })
    $notes | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $Evidence 'foobar-owned-windows.json') -Encoding UTF8
    Say ('Foobar-owned UI observation: '+($notes|ConvertTo-Json -Depth 6 -Compress))
}
function TryFoobarNullOutput([int]$ownedId, [string]$exe) {
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $ae=[Windows.Automation.AutomationElement]
    $null=StartOwned $exe '/config'
    Start-Sleep -Seconds 1
    $ws=@(OwnWindows $ownedId | Where-Object {$_.Current.Name -match '^Preferences'})
    if($ws.Count -ne 1) { Say 'Foobar fallback: there is not exactly one Preferences window; cannot select Null Output.'; return $false }
    $w=$ws[0]
    $item=FindUia $w ($ae::NameProperty) 'Output'; $select=$null
    if(!$item) {
        $play=FindUia $w ($ae::NameProperty) 'Playback'; $expand=$null
        if($play -and $play.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$expand)) {$expand.Expand()}
        $item=FindUia $w ($ae::NameProperty) 'Output'
    }
    if(!$item -or !$item.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$select)) {
        Say 'Foobar fallback: output settings tree is not exposed via UIA.'; return $false
    }
    $select.Select(); Start-Sleep -Milliseconds 550
    $combo=FindUia $w ($ae::ControlTypeProperty) ([Windows.Automation.ControlType]::ComboBox); $open=$null
    if(!$combo -or !$combo.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$open)) { return $false }
    $open.Expand(); Start-Sleep -Milliseconds 400
    $option=FindUia $combo ($ae::NameProperty) 'Null Output'
    if(!$option) { $option=FindUia $w ($ae::NameProperty) 'Null Output' }
    $selected=$null
    if(!$option -or !$option.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$selected)) {
        $open.Collapse(); Say 'Foobar fallback: Null Output choice not exposed via UIA.'; return $false
    }
    $selected.Select(); $open.Collapse()
    $ok=FindUia $w ($ae::NameProperty) 'OK'
    if(!(InvokeUia $ok)) { return $false }
    Say 'Foobar benchmark fallback: selected its own Null Output via Preferences; no physical/audio endpoint claim.'
    return $true
}
function RunSourceProbe([string]$caseName) {
    $probeExe=(Resolve-Path -LiteralPath $Probe).Path
    $out=Join-Path $Evidence ($caseName+'.ndjson')
    $err=Join-Path $Evidence ($caseName+'-errors.txt')
    $p=Start-Process -FilePath $probeExe -ArgumentList $Player -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
    $script:children.Add($p)
    if(!$p.WaitForExit(90000) -or $p.ExitCode -ne 0) {
        if(Test-Path -LiteralPath $out) { Get-Content -LiteralPath $out | Write-Host }
        throw "Tagged adapter $caseName did not complete successfully"
    }
    Get-Content -LiteralPath $out | ForEach-Object { Write-Host $_ }
    $rows=@(Get-Content -LiteralPath $out | Where-Object { $_.StartsWith('{') } | ForEach-Object { $_|ConvertFrom-Json -AsHashtable })
    $result=@($rows|Where-Object { $_.stage -eq 'result' })
    if($result.Count -ne 1) { throw 'Probe did not emit one final result' }
    return $result[0]
}
function RunAimpComparison([int]$ownedId,[string]$exe,[string]$fixtureA,[string]$fixtureB) {
    $zip=Join-Path $work 'official-aimp-sdk-5.40.zip'
    Download 'https://aimp.ru/?do=download.file&id=15' $zip @('aimp.ru','www.aimp.ru')
    $sha=CheckHash $zip '5ecf7225f522a4c2de45b7b958d0edb4363b218caccfd141289bd5e675bb50d1'
    $sdk=Join-Path $work 'aimp-sdk'
    Expand-Archive -LiteralPath $zip -DestinationPath $sdk
    $head=@(Get-ChildItem -LiteralPath $sdk -Recurse -File -Include *.h,*.hpp,*.pas |
        Select-String -Pattern 'AIMP_RA_CMD_' | Select-Object -First 180)
    if($head.Count -eq 0) { throw 'Could not find the AIMP 5.40 SDK remote-command header in the publisher-pinned package' }
    $all=($head | ForEach-Object {$_.Line.Trim()}) -join [Environment]::NewLine
    $snippet=@($head|ForEach-Object{[ordered]@{header=[IO.Path]::GetFileName($_.Path); line=$_.LineNumber; text=$_.Line.Trim()}})
    $snippet|ConvertTo-Json -Depth 5|Set-Content -LiteralPath (Join-Path $Evidence 'official-remote-sdk-evidence.json') -Encoding utf8
    $assignments=[regex]::Matches($all,'(?m)\b(AIMP_RA_CMD_\w+)\s*=\s*([0-9]+|AIMP_RA_CMD_BASE\s*\+\s*[0-9]+)\s*;')
    $baseCommand=@($assignments|Where-Object {$_.Groups[1].Value -eq 'AIMP_RA_CMD_BASE'}|ForEach-Object {[int]$_.Groups[2].Value}|Select-Object -Unique)
    if($baseCommand.Count -ne 1 -or $baseCommand[0] -ne 10) { throw 'Official AIMP SDK command base was not uniquely verified as 10' }
    $publishedExpectations=[ordered]@{PLAY=13; PLAYPAUSE=14; PAUSE=15; STOP=16; NEXT=17; PREV=18}
    foreach($entry in $publishedExpectations.GetEnumerator()) {
        $macro='AIMP_RA_CMD_'+$entry.Key
        $values=@($assignments|Where-Object {$_.Groups[1].Value -eq $macro}|ForEach-Object{
            $rhs=$_.Groups[2].Value
            if($rhs -match '^AIMP_RA_CMD_BASE\s*\+\s*([0-9]+)$') { $baseCommand[0]+[int]$Matches[1] }
            else { [int]$rhs }
        }|Select-Object -Unique)
        if($values.Count -ne 1 -or $values[0] -ne $entry.Value) {
            throw "Published SDK does not verify $macro=$($entry.Value); refusing unverified control."
        }
        Say "$macro resolved to $($values[0]) in the publisher-pinned SDK."
    }
    $resume=@($snippet|Where-Object {$_.text -match '\bAIMP_RA_CMD_\w*RESUME\b'})
    if($resume.Count -gt 0) { throw 'Found a separately named official Remote Resume command; inspect that header before testing more.' }
    Say 'Independent header validation passed: separate Remote Play and PlayPause; no dedicated Remote Resume command published.'
    $probeExe=(Resolve-Path -LiteralPath $Probe).Path
    $out=Join-Path $Evidence 'aimp-ab-independent-sdk.ndjson'
    $err=Join-Path $Evidence 'aimp-ab-errors.txt'
    $argsList=@('--aimp-ab',[string]$ownedId,(Quote $exe),(Quote $fixtureA),(Quote $fixtureB)) -join ' '
    $f=Start-Process -FilePath $probeExe -ArgumentList $argsList -PassThru -RedirectStandardOutput $out -RedirectStandardError $err
    $script:children.Add($f)
    if(!$f.WaitForExit(185000) -or $f.ExitCode -ne 0) {
        if(Test-Path -LiteralPath $out) { Get-Content -LiteralPath $out | Write-Host }
        throw 'AIMP independent transport verification did not complete successfully'
    }
    Get-Content -LiteralPath $out | ForEach-Object { Write-Host $_ }
    $steps=@(Get-Content -LiteralPath $out | Where-Object { $_.StartsWith('{') } | ForEach-Object { $_|ConvertFrom-Json -AsHashtable })
    $verdict=@($steps|Where-Object { $_.stage -eq 'aimp-ab-result' })
    if($verdict.Count -ne 1) { throw 'AIMP A/B emitted no unique final result' }
    $natural=@($steps|Where-Object {$_.stage -eq 'aimp-natural-result'})
    if($natural.Count -ne 1) { throw 'The natural-playback AIMP comparison did not report a unique result' }
    return @{ sdkSha256=$sha; resumeRemoteCommandPresent=$false; actualWindowsSession=@($steps|Where-Object {$_.stage -eq 'aimp-real-smtc'});
        trials=$verdict[0]; naturalPlayback=$natural[0] }
}
function GetBrowserState([string]$profile,[string]$uri) {
    $raw= & node (Join-Path $PSScriptRoot 'edge-fixture.mjs') $profile $uri 'state'
    if($LASTEXITCODE) { throw 'The local browser playback state could not be observed' }
    return ($raw|ConvertFrom-Json -AsHashtable)
}
function ObserveReleaseUi([Diagnostics.Process]$p,[string]$profile,[string]$uri) {
    $result=[ordered]@{ cardFound=$false; fixtureText=$null; window=$null; before=$null; paused=$null; resumed=$null; uiPauseObserved=$false; uiResumeObserved=$false; note=$null }
    try {
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
        $ae=[Windows.Automation.AutomationElement]
        $until=[DateTime]::UtcNow.AddSeconds(15); $win=$null
        while([DateTime]::UtcNow -lt $until -and !$p.HasExited) {
            foreach($candidate in @(OwnWindows $p.Id)) {
                foreach($name in @('MelosQA-Tone-Alpha','MelosQA-Tone-Beta','MelosQA-Tone-Alpha.wav','MelosQA-Tone-Beta.wav')) {
                    $label=FindUia $candidate ($ae::NameProperty) $name
                    if($label -and !$label.Current.IsOffscreen) {
                        $win=$candidate; $result.cardFound=$true
                        $result.fixtureText=$label.Current.Name; $result.window=$candidate.Current.Name
                        break
                    }
                }
                if($win){break}
            }
            if($win){break}
            Start-Sleep -Milliseconds 300
        }
        if(!$win) { $result.note='No visible fixture title in the unmodified release desktop card'; return $result }
        if(!$profile -or !$uri) { $result.note='Confirmed packaged desktop card track title; no UI transport verification'; return $result }
        $buttonIds=@('PlayButton','WidePlayButton','SquarePlayButton','BarPlayButton')
        $active=$null
        foreach($id in $buttonIds) {
            $button=FindUia $win ($ae::AutomationIdProperty) $id
            if($button -and !$button.Current.IsOffscreen -and $button.Current.IsEnabled) { $active=$button; break }
        }
        if(!$active){$result.note='Packaged UI visible but no enabled transport button exposed'; return $result}
        $result.before=GetBrowserState $profile $uri
        if($result.before.paused){$result.note='Browser no longer playing before UI control';return $result}
        if(!(InvokeUia $active)){$result.note='Packaged button does not support UIA invoke';return $result}
        Start-Sleep -Milliseconds 1200
        $result.paused=GetBrowserState $profile $uri
        $result.uiPauseObserved=$result.paused.paused -and $result.paused.title -eq $result.before.title
        if($result.uiPauseObserved -and (InvokeUia $active)) {
            Start-Sleep -Milliseconds 1200
            $result.resumed=GetBrowserState $profile $uri
            $result.uiResumeObserved=!$result.resumed.paused -and $result.resumed.title -eq $result.before.title -and $result.resumed.time -gt $result.paused.time
        }
    } catch { $result.note=$_.Exception.Message }
    return $result
}
function MusicPlayer2HostEvidence([int]$ownedId) {
    $out=[ordered]@{ playerDlls=@(); audioDevices=@(); userWindows=@(); onlySyntheticAudioSink='SDL dummy, no physical audio claim'; error=$null }
    try {
        $p=Get-Process -Id $ownedId
        $out.playerDlls=@($p.Modules|Where-Object {$_.ModuleName -match 'bass|ffmpeg|sdl|audio|dsound|winmm'}|
            ForEach-Object {$_.ModuleName} | Select-Object -Unique -First 26)
        $out.audioDevices=@(Get-PnpDevice -Class AudioEndpoint -PresentOnly -ErrorAction SilentlyContinue|
            Select-Object Status,FriendlyName)
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
        $out.userWindows=@(OwnWindows $ownedId | ForEach-Object {
            $w=$_
            @{caption=$w.Current.Name; controls=@($w.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)|
                ForEach-Object {$_.Current.Name} | Where-Object {$_ -and $_ -match 'Error|Output|Device|Playback|MelosQA|Unsupported|Unable|Audio|cannot|失败|错误|设备|音频'} |
                Select-Object -Unique -First 24)}
        })
    } catch { $out.error=$_.Exception.Message }
    return $out
}
function StartReleaseInProfile([string]$exe,[string]$qaProfile) {
    $oldData=[Environment]::GetEnvironmentVariable('AFMEDIABAR_DATA_DIR')
    try {
        [Environment]::SetEnvironmentVariable('AFMEDIABAR_DATA_DIR',$qaProfile)
        return (StartOwned $exe '--startup')
    } finally { [Environment]::SetEnvironmentVariable('AFMEDIABAR_DATA_DIR',$oldData) }
}
function ReadMusicPlayer2Playlist([string]$file,[string]$fixtureA) {
    if(!(Test-Path -LiteralPath $file -PathType Leaf)) { return @{exists=$false; exactEntries=0; fixtureEntries=0; foreignAudioEntries=0; sha256=$null} }
    $lines=@(Get-Content -LiteralPath $file)
    $exact=@($lines|Where-Object { $_ -and $_.IndexOf($fixtureA,[StringComparison]::OrdinalIgnoreCase) -ge 0 })
    $name=[IO.Path]::GetFileName($fixtureA)
    $fixtureLines=@($lines|Where-Object { $_ -and $_.IndexOf($name,[StringComparison]::OrdinalIgnoreCase) -ge 0 })
    $foreign=@($lines|Where-Object { $_ -match '\.(wav|flac|mp3)(?:\s|$|\|)' -and $_ -notmatch [regex]::Escape($name) })
    return @{exists=$true; exactEntries=$exact.Count; fixtureEntries=$fixtureLines.Count; foreignAudioEntries=$foreign.Count; sha256=(Get-FileHash -LiteralPath $file).Hash}
}
function WaitMusicPlayer2Playlist([string]$file,[string]$fixtureA,[int]$want) {
    $until=[DateTime]::UtcNow.AddSeconds(7); $state=$null
    do {
        try {
            $state=ReadMusicPlayer2Playlist $file $fixtureA
            if($state.exactEntries -eq $want -and $state.fixtureEntries -eq $want) { return $state }
        } catch {}
        Start-Sleep -Milliseconds 200
    } while([DateTime]::UtcNow -lt $until)
    return $state
}
function CardHeart([Diagnostics.Process]$p,[string]$wantedLabel,[int]$seconds) {
    $ae=[Windows.Automation.AutomationElement]
    $end=[DateTime]::UtcNow.AddSeconds($seconds); $seen=$null
    do {
        foreach($win in @(OwnWindows $p.Id)) {
            try {
                $track=FindUia $win ($ae::NameProperty) 'MelosQA-Tone-Alpha'
                if(!$track -or $track.Current.IsOffscreen) { $track=FindUia $win ($ae::NameProperty) 'MelosQA-Tone-Alpha.wav' }
                if(!$track -or $track.Current.IsOffscreen) { continue }
                foreach($id in @('FavoriteButton','WideFavoriteButton','BarFavoriteButton','SquareFavoriteButton')) {
                    $heart=FindUia $win ($ae::AutomationIdProperty) $id
                    if(!$heart -or $heart.Current.IsOffscreen -or !$heart.Current.IsEnabled) { continue }
                    $label=$heart.Current.Name
                    $seen=$label
                    if($label -match $wantedLabel) { return @{element=$heart; label=$label; card=$win.Current.Name} }
                }
            } catch [Windows.Automation.ElementNotAvailableException] {}
        }
        Start-Sleep -Milliseconds 250
    } while(!$p.HasExited -and [DateTime]::UtcNow -lt $end)
    return @{element=$null; label=$seen; card=$null}
}
function CloseOwnedRelease([Diagnostics.Process]$p) {
    if (!$p.HasExited) {
        $null=$p.CloseMainWindow()
        if(!$p.WaitForExit(2200)) { $p.Kill($true); $null=$p.WaitForExit(3000) }
        if(!$p.HasExited) { throw 'Only the disposable Melos process was targeted; it did not close before the reload test' }
    }
}
function VerifyMusicPlayer2Heart([Diagnostics.Process]$p,[string]$app,[string]$qaProfile,[string]$playerExe,[string]$fixtureA) {
    $out=[ordered]@{
        baseline=$null; afterLike=$null; afterMelosRestart=$null; afterUnlike=$null
        addLabel=$null; removeLabel=$null; restoredLabel=$null; readbackAfterRestartLabel=$null
        diskAddVerified=$false; diskRemoveVerified=$false; packageReadbackAfterRestart=$false; onOffVerified=$false; note=$null
    }
    try {
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
        $file=Join-Path (Split-Path -Parent $playerExe) 'playlist\favourite.playlist'
        $nativePlaylistDir=Split-Path -Parent $file
        if(!(Test-Path -LiteralPath $nativePlaylistDir -PathType Container)) {
            $out.note='MusicPlayer2 did not create an isolated portable playlist directory; refuse to alter anything else.'
            return $out
        }
        $out.baseline=ReadMusicPlayer2Playlist $file $fixtureA
        if($out.baseline.foreignAudioEntries -ne 0 -or $out.baseline.fixtureEntries -ne 0){
            $out.note='Not an empty isolated favorites baseline; no UI change made.'
            return $out
        }
        $addText='^(Add to|加入我喜欢)'
        $unlikeText='^(Remove from|取消喜欢)'
        $heart=CardHeart $p $addText 10
        $out.addLabel=$heart.label
        if(!$heart.element) { $out.note='No enabled unliked heart exposed in the packaged card for the actual fixture track'; return $out }
        if(!(InvokeUia $heart.element)) { $out.note='The real packaged heart did not permit a normal UI Automation click'; return $out }
        $out.afterLike=WaitMusicPlayer2Playlist $file $fixtureA 1
        $out.diskAddVerified=$null -ne $out.afterLike -and $out.afterLike.exactEntries -eq 1 -and $out.afterLike.fixtureEntries -eq 1 -and $out.afterLike.foreignAudioEntries -eq 0
        if(!$out.diskAddVerified) { $out.note='Packaged heart did not produce a unique exact fixture entry in the real MusicPlayer2 playlist'; return $out }
        $liked=CardHeart $p $unlikeText 8
        $out.removeLabel=$liked.label
        if(!$liked.element) { $out.note='Player saved the fixture, but Melos did not display the expected liked label'; return $out }
        # Restart only Melos. The independent player and its real favorite playlist stay in place.
        CloseOwnedRelease $p
        $second=StartReleaseInProfile $app $qaProfile
        Start-Sleep -Seconds 3
        $persisted=CardHeart $second $unlikeText 14
        $out.readbackAfterRestartLabel=$persisted.label
        $out.afterMelosRestart=ReadMusicPlayer2Playlist $file $fixtureA
        $out.packageReadbackAfterRestart=$null -ne $persisted.element -and $out.afterMelosRestart.exactEntries -eq 1 -and $out.afterMelosRestart.sha256 -eq $out.afterLike.sha256
        if(!$out.packageReadbackAfterRestart){$out.note='After restart, saved entry remains but packaged liked label did not read back';return $out}
        if(!(InvokeUia $persisted.element)) {$out.note='After restart, heart could not be clicked for removal'; return $out}
        $out.afterUnlike=WaitMusicPlayer2Playlist $file $fixtureA 0
        $out.diskRemoveVerified=$null -ne $out.afterUnlike -and $out.afterUnlike.exactEntries -eq 0 -and $out.afterUnlike.fixtureEntries -eq 0 -and $out.afterUnlike.foreignAudioEntries -eq 0
        $reset=CardHeart $second $addText 8
        $out.restoredLabel=$reset.label
        $out.onOffVerified=$out.diskAddVerified -and $out.packageReadbackAfterRestart -and $out.diskRemoveVerified -and $null -ne $reset.element
        if(!$out.onOffVerified) {$out.note='Removal was not confirmed at both independent playlist and packaged UI layers'}
    } catch { $out.note=$_.Exception.Message }
    return $out
}
function ReleaseSmoke([string]$profile,[string]$uri,[string]$playerExe,[string]$fixtureA) {
    $zip=Join-Path $work 'melos.zip'
    Download 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' $zip @('github.com','release-assets.githubusercontent.com','objects.githubusercontent.com')
    $hash=CheckHash $zip '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
    $dest=Join-Path $work 'melos-release'
    Expand-Archive -LiteralPath $zip -DestinationPath $dest
    $choices=@(Get-ChildItem -LiteralPath $dest -Filter AFMediaBar.exe -Recurse -File)
    if ($choices.Count -ne 1) { throw 'Expected unique release executable' }
    $app=$choices[0].FullName
    BlockExternal $app
    $fi=$choices[0].VersionInfo
    if ($fi.FileMajorPart -ne 1 -or $fi.FileMinorPart -ne 4 -or $fi.FileBuildPart -ne 2) { throw 'Release executable version does not match tagged target' }
    $qaProfile=Join-Path $work 'melos-release-profile'
    New-Item -ItemType Directory -Path $qaProfile|Out-Null
    '{"schemaVersion":2,"settings":{"taskbarBarEnabled":false,"lyricsEnabled":false,"desktopCard":{"isOpen":true,"lyricsVisible":false,"left":40,"top":40}}}' |
        Set-Content -LiteralPath (Join-Path $qaProfile 'settings.json') -Encoding utf8
    $p=StartReleaseInProfile $app $qaProfile
    Start-Sleep -Seconds 5
    $p.Refresh()
    $alive=!$p.HasExited
    $ui=if($alive){ObserveReleaseUi $p $profile $uri}else{$null}
    if($alive -and $Player -eq 'musicplayer2') {
        $summary.musicPlayer2Favorite=VerifyMusicPlayer2Heart $p $app $qaProfile $playerExe $fixtureA
    }
    return @{sha256=$hash; productVersion=$fi.ProductVersion; peArchitecture=(PeMachine $app); aliveAfter5s=$alive; pid=$p.Id
        scope='unmodified official release (portable ZIP); optional isolated desktop card title and browser-side readback evidence'
        desktopCard=$ui}
}
try {
    Say ("$($summary.os) build $($summary.osBuild); shell session $($summary.session); interactive=$($summary.userInteractive)")
    foreach($service in @('AudioEndpointBuilder','Audiosrv')) {
        try {
            Start-Service $service -ErrorAction Stop
            Say "Windows audio service $service state=$((Get-Service $service).Status)"
        } catch { Say "Windows audio service $service could not start: $($_.Exception.Message)" }
    }
    $fx=Join-Path $work 'fixture'
    & python (Join-Path $PSScriptRoot 'fixture.py') $fx
    if($LASTEXITCODE -ne 0) { throw 'Fixture generation failed' }
    $mp=Join-Path $fx 'play.m3u8'
    $fixtureA=Join-Path $fx 'MelosQA-Tone-Alpha.wav'
    $fixtureB=Join-Path $fx 'MelosQA-Tone-Beta.wav'
    $profile=$null; $uri=$null
    $binary=InstallPlayer
    $proc=$null
    switch ($productKey) {
        'foobar' {
            BlockExternal $binary
            $proc=StartOwned $binary ('/immediate '+(Quote $fixtureA)+' '+(Quote $fixtureB))
            Start-Sleep -Milliseconds 1600
            try { AcceptFoobarAppearance $proc.Id } catch { Say "First-run appearance dialog unavailable to UIA: $($_.Exception.Message)" }
            $null=StartOwned $binary '/play'
        }
        'aimp' {
            BlockExternal $binary
            $proc=StartOwned $binary ('/ADD_PLAY '+(Quote $fixtureA)+' '+(Quote $fixtureB))
        }
        'musicplayer2' {
            BlockExternal $binary
            $oldDriver=[Environment]::GetEnvironmentVariable('SDL_AUDIODRIVER')
            try {
                [Environment]::SetEnvironmentVariable('SDL_AUDIODRIVER','dummy')
                $proc=StartOwned $binary (Quote $fixtureA)
            } finally { [Environment]::SetEnvironmentVariable('SDL_AUDIODRIVER',$oldDriver) }
            Start-Sleep -Seconds 3
        }
        'vlc' {
            # VLC RC listens only on IPv4 loopback for this disposable fixture; keep its
            # default desktop interface active and collect its independent playback position.
            $port=LocalPort
            $proc=StartOwned $binary ("--no-qt-privacy-ask --no-metadata-network-access --no-video --extraintf=rc --rc-host=127.0.0.1:$port --rc-quiet "+(Quote $mp))
            Start-Sleep -Seconds 2
            $summary.fixture=ObserveVlc $port
        }
        {$_ -in @('edge','chrome','brave')} {
            $html=Join-Path $fx 'fixture.html'; Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'fixture.html') -Destination $html
            $uri=([Uri]$html).AbsoluteUri
            $profile=Join-Path $work ("fixture-"+$Player+"-profile")
            $proc=StartOwned $binary ('--no-first-run --no-default-browser-check --disable-background-networking --remote-debugging-port=0 --user-data-dir='+(Quote $profile)+' '+(Quote $uri))
            & node (Join-Path $PSScriptRoot 'edge-fixture.mjs') $profile $uri | Tee-Object -FilePath (Join-Path $Evidence 'edge-playback.json')
            if($LASTEXITCODE -ne 0) { throw 'Browser local fixture transport failed' }
            $summary.fixture=Get-Content -LiteralPath (Join-Path $Evidence 'edge-playback.json') -Raw|ConvertFrom-Json -AsHashtable
        }
    }
    $proc.Refresh()
    if($proc.HasExited) {
        $name=[IO.Path]::GetFileNameWithoutExtension($binary)
        $replacement=@(Get-Process -Name $name -ErrorAction SilentlyContinue|Where-Object {$_.Path -ieq $binary -and $_.SessionId -eq $summary.session })
        if($replacement.Count -lt 1) { throw 'No verified matching player process stayed running' }
        # Fresh GitHub-hosted guest only. Do not add unrelated processes to cleanup.
        $summary.launch=@{initialPid=$proc.Id; matchingProcessPids=@($replacement.Id); window=$replacement[0].MainWindowTitle; session=$summary.session}
    } else {
        $summary.launch=@{initialPid=$proc.Id; matchingProcessPids=@($proc.Id); window=$proc.MainWindowTitle; session=$proc.SessionId}
    }
    Say ('LAUNCHED '+($summary.launch|ConvertTo-Json -Compress -Depth 5))
    $probeExe=(Resolve-Path -LiteralPath $Probe).Path
    BlockExternal $probeExe
    if($Player -eq 'aimp-ab'){
        $summary.aimpComparison=RunAimpComparison ($summary.launch.matchingProcessPids[0]) $binary $fixtureA $fixtureB
    } else {
    $result=RunSourceProbe 'tagged-adapter'
    if($Player -eq 'musicplayer2' -and $result.nativeFixture -and !$result.nativePlaying -and !$result.melosPlaying) {
        $summary.musicPlayer2Initial=$result
        # The official CLI routes this through the existing player; not a synthetic SMTC session.
        Say 'MusicPlayer2 loaded the WAV but is paused: trying its official -play_pause command once.'
        $null=StartOwned $binary '-play_pause'
        Start-Sleep -Milliseconds 900
        $result=RunSourceProbe 'musicplayer2-after-native-play'
    }
    $summary.sourceProbe=$result
    if($null -eq $summary.fixture) {
        $summary.fixture=@{fixturePlayback=([bool]$result.elapsedNative -or [bool]$result.elapsedEngine)
            path='position advancement in player GSMTC or tagged Melos adapter; no direct speaker/loopback claim'}
    }
    if($Player -eq 'foobar' -and !$summary.fixture.fixturePlayback) {
        try {
            [int]$ourFoobar=$summary.launch.matchingProcessPids[0]
            ObserveFoobarWindows $ourFoobar
            if(TryFoobarNullOutput $ourFoobar $binary) {
                $null=StartOwned $binary '/play'
                $trial=RunSourceProbe 'foobar-null-output-adapter'
                $summary.foobarNullOutputTrial=@{selected=$true; fixturePlayback=($trial.elapsedNative -or $trial.elapsedEngine); sourceProbe=$trial}
            } else { $summary.foobarNullOutputTrial=@{selected=$false; fixturePlayback=$false} }
        } catch { $summary.foobarNullOutputTrial=@{selected=$false; error=$_.Exception.Message}; Say ('Foobar optional evidence error: '+$_.Exception.Message) }
    }
    if($Player -eq 'musicplayer2') {
        $summary.musicPlayer2HostEvidence=MusicPlayer2HostEvidence ($summary.launch.matchingProcessPids[0])
    }
    if($Player -in @('aimp','edge','brave','musicplayer2')) { $summary.releaseStartup=ReleaseSmoke $profile $uri $binary $fixtureA }
    }

} catch {
    $summary.error=$_.Exception.Message
    Say ("INFRA / SETUP BLOCKED: "+$summary.error)
    throw
} finally {
    $summary|ConvertTo-Json -Depth 16|Set-Content -LiteralPath (Join-Path $Evidence 'result.json') -Encoding UTF8
    Say ('RESULT '+($summary|ConvertTo-Json -Depth 16 -Compress))
    foreach($p in $script:children) {
        try {
            if(!$p.HasExited) { $null=$p.CloseMainWindow(); if(!$p.WaitForExit(1400)){ $p.Kill($true) } }
        } catch {}
    }
    foreach($rule in $script:firewalls) { Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue }
}
