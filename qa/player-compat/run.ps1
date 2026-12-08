param(
    [Parameter(Mandatory)][ValidateSet('aimp','foobar','vlc','edge')][string]$Player,
    [Parameter(Mandatory)][string]$Probe,
    [Parameter(Mandatory)][string]$Evidence
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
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
    os=$os.Caption; osBuild=$os.BuildNumber; cpuArchitecture=$env:PROCESSOR_ARCHITECTURE
    userInteractive=[Environment]::UserInteractive; session=(Get-Process -Id $PID).SessionId
    install=$null; launch=$null; fixture=$null; sourceProbe=$null; releaseStartup=$null; error=$null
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
function InstallPlayer {
    $pkg=Join-Path $work "$Player-setup.exe"
    $dest=Join-Path $work "$Player-app"
    switch ($Player) {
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
            Download 'https://download.videolan.org/pub/videolan/vlc/3.0.23/win64/vlc-3.0.23-win64.exe' $pkg @('download.videolan.org')
            $hash=CheckHash $pkg '20ad191348684b470ddc4e05204316f3d8e39655f412b3e392a0eef97639daaf'
            $signature=Sign $pkg
            $ci=StartOwned $pkg "/S /D=$dest"; AwaitResult $ci 120
            $exe=ResolveProgram @((Join-Path $dest 'vlc.exe'),"$env:ProgramFiles\VideoLAN\VLC\vlc.exe")
            $kind='official x64 installer (standard Qt GUI, no SMTC extension added)'
        }
        'edge' {
            $website='https://www.microsoft.com/edge'
            $exe=ResolveProgram @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe","$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe")
            $signature=Sign $exe
            if ($signature.status -ne 'Valid' -or $signature.publisher -notmatch 'Microsoft Corporation') { throw 'Runner Edge publisher could not be verified' }
            $hash=(Get-FileHash -LiteralPath $exe).Hash
            $kind='preinstalled signed Windows runner Edge; fresh empty profile'
        }
    }
    $info=(Get-Item -LiteralPath $exe).VersionInfo
    $summary.install=@{ path=$exe; fileVersion=$info.FileVersion; productVersion=$info.ProductVersion
        kind=$kind; verification=$signature; pinnedPackageSha256=$hash; officialPage=$website }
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
function ReleaseSmoke {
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
    $p=StartOwned $app
    Start-Sleep -Seconds 5
    $p.Refresh()
    return @{sha256=$hash; productVersion=$fi.ProductVersion; aliveAfter5s=(!$p.HasExited); pid=$p.Id
        scope='unmodified release startup only; source integration checked by tagged adapter separately; no visible UI assertion'}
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
    $binary=InstallPlayer
    $proc=$null
    switch ($Player) {
        'foobar' {
            BlockExternal $binary
            $proc=StartOwned $binary ((Quote $mp)+' /play')
            Start-Sleep -Milliseconds 1600
            try { AcceptFoobarAppearance $proc.Id } catch { Say "First-run appearance dialog unavailable to UIA: $($_.Exception.Message)" }
            $null=StartOwned $binary '/play'
        }
        'aimp' {
            BlockExternal $binary
            $proc=StartOwned $binary ('/ADD_PLAY '+(Quote $mp))
        }
        'vlc' {
            # VLC RC listens only on IPv4 loopback for this disposable fixture; keep its
            # default desktop interface active and collect its independent playback position.
            $port=LocalPort
            $proc=StartOwned $binary ("--no-qt-privacy-ask --no-metadata-network-access --no-video --extraintf=rc --rc-host=127.0.0.1:$port --rc-quiet "+(Quote $mp))
            Start-Sleep -Seconds 2
            $summary.fixture=ObserveVlc $port
        }
        'edge' {
            $html=Join-Path $fx 'fixture.html'; Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'fixture.html') -Destination $html
            $uri=([Uri]$html).AbsoluteUri
            $profile=Join-Path $work 'fixture-edge-profile'
            $proc=StartOwned $binary ('--no-first-run --no-default-browser-check --disable-background-networking --remote-debugging-port=0 --user-data-dir='+(Quote $profile)+' '+(Quote $uri))
            & node (Join-Path $PSScriptRoot 'edge-fixture.mjs') $profile $uri | Tee-Object -FilePath (Join-Path $Evidence 'edge-playback.json')
            if($LASTEXITCODE -ne 0) { throw 'Edge local fixture transport failed' }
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
    $out=Join-Path $Evidence 'tagged-adapter.ndjson'
    $p=Start-Process -FilePath $probeExe -ArgumentList $Player -PassThru -RedirectStandardOutput $out -RedirectStandardError (Join-Path $Evidence 'adapter-errors.txt')
    $script:children.Add($p)
    AwaitResult $p 90
    Get-Content -LiteralPath $out | ForEach-Object{ Write-Host $_ }
    $rows=@(Get-Content -LiteralPath $out | Where-Object { $_.StartsWith('{') } | ForEach-Object { $_|ConvertFrom-Json -AsHashtable })
    $result=@($rows|Where-Object { $_.stage -eq 'result' })
    if($result.Count -ne 1) { throw 'Probe did not emit one final result' }
    $summary.sourceProbe=$result[0]
    if($null -eq $summary.fixture) {
        $summary.fixture=@{fixturePlayback=([bool]$result[0].elapsedNative -or [bool]$result[0].elapsedEngine)
            path='position advancement in player GSMTC or tagged Melos adapter; no direct speaker/loopback claim'}
    }
    # Only one matrix cell fetches the separately verified 143 MiB release.
    if($Player -eq 'aimp') { $summary.releaseStartup=ReleaseSmoke }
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
