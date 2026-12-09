param([Parameter(Mandatory)][ValidateSet('spike2-native','spike4-settings')][string]$Case,
      [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Pin)
$ErrorActionPreference='Stop';$PSNativeCommandUseErrorActionPreference=$false
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Only on disposable GitHub-hosted Windows.'
}
$loc = Join-Path $env:GITHUB_WORKSPACE 'prototype-source'
$head = (& git -C $loc rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $head -cne $Pin) { throw 'Prototype checkout did not match the locked source commit.' }
$work=Join-Path $env:RUNNER_TEMP 'melos-v2-spike5-private'
$evidence=Join-Path $env:RUNNER_TEMP 'melos-v2-spike5-evidence'
New-Item -ItemType Directory -Path $work,$evidence | Out-Null
$schema="^(?:webview2loader(?:static)?\.dll|microsoft\.web\.webview2(?:\.[a-z0-9_.-]+)?\.dll|edgewebview2\.dll|msedgewebview2(?:\.exe|\.dll)|embeddedbrowserwebview\.dll|msedge(?:\.dll|\.exe)|edgehtml\.dll|libcef\.dll|cefsharp(?:\.[a-z0-9_.-]+)?\.(?:dll|exe)|chrome(?:\.dll|\.exe)|chromium(?:\.dll|\.exe)|firefox\.exe|xul\.dll|electron(?:\.dll|\.exe)|webkit(?:2)?\.dll|qt[56]webenginecore\.dll|mshtml\.dll)$"
function Say([string]$text) {
    Write-Host $text
    $text | Add-Content -LiteralPath (Join-Path $evidence 'summary.txt') -Encoding utf8
    $text | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
}
function Good([bool]$b,[string]$text) {
    if(!$b) { Say "NOT ESTABLISHED: $text";throw $text }
    Say "PASS: $text"
}
function NativeExit([string]$stage) { if($LASTEXITCODE -ne 0) {throw "$stage failed, exit $LASTEXITCODE"} }
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs=(& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
if(!$vs) {throw 'MSVC x64 toolchain not found.'}
& (Join-Path $vs 'Common7\Tools\Launch-VsDevShell.ps1') -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
$cl=(Get-Command cl.exe).Source
$os=Get-CimInstance Win32_OperatingSystem
Say "$Case; exact source $head on $($os.Caption) $($os.Version), runner image $env:ImageVersion, MSVC $((Get-Item -LiteralPath $cl).VersionInfo.FileVersion)."
$trace=Join-Path $work 'Spike5OwnedTrace.exe'
$dll=Join-Path $work 'AuditTransientSentinel.dll'
Push-Location $work
try {
    & $cl /nologo /O2 /MT /EHsc /std:c++20 (Join-Path $PSScriptRoot 'TraceAudit.cpp') '/link' ('/OUT:'+$trace) advapi32.lib tdh.lib
    NativeExit 'compile private ETW observer and benign dynamic-load/child canary'
    & $cl /nologo /O2 /MT /LD (Join-Path $PSScriptRoot 'CanaryDll.cpp') '/link' ('/OUT:'+$dll)
    NativeExit 'compile transient canary DLL'
} finally { Pop-Location }
$installedBefore=@(Get-Process -Name 'msedgewebview2' -ErrorAction SilentlyContinue).Count
Say "Unattributed msedgewebview2 processes visible before tracing: $installedBefore; excluded, not part of any prototype verdict."
$etl=Join-Path $work 'private-process-image.etl'
$parsed=Join-Path $work 'private-parsed.tsv'
$name='MelosV2Spike5-'+[guid]::NewGuid().ToString('N')
& $trace --start $name $etl | Out-Host
NativeExit 'start private kernel Process/Image ETW session'
$runtimeError=$null;$ownedNative=@();$rootNames=@();$marker=$null
$runOutput=Join-Path $work 'prototype-runtime.txt'
try {
    $canary=(& $trace --canary $dll | Out-String)
    NativeExit 'run transient loader + descendant canary'
    $mm=[regex]::Match($canary,'parent=(\d+) child=(\d+)')
    if(!$mm.Success) { throw 'Canary did not disclose the two owned process IDs.' }
    $parentPid=[int]$mm.Groups[1].Value;$childPid=[int]$mm.Groups[2].Value
    switch($Case) {
        'spike2-native' {
            & (Join-Path $loc 'experiments\v2\native-footprint\RunHosted.ps1') *>&1 | Tee-Object -FilePath $runOutput
            $priv=Join-Path $env:RUNNER_TEMP 'melos-v2-native-private'
            $ownedNative=@(
                (Join-Path $priv 'bundle\MelosV2Spike2.exe'),
                (Join-Path $priv 'bundle\MelosV2Native.dll'),
                (Join-Path $priv 'MelosV2MediaFixture.exe')
            )
            $rootNames=@('melosv2spike2.exe','melosv2mediafixture.exe')
        }
        'spike4-settings' {
            $powershell=Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
            & $powershell -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File (Join-Path $loc 'qa\v2-spike4-settings\TestHosted.ps1') *>&1 | Tee-Object -FilePath $runOutput
            NativeExit 'unchanged native Settings/UIA/IPC suite'
            $scopes=@(Get-ChildItem -LiteralPath $env:RUNNER_TEMP -Directory -Filter 'melos-spike4-*')
            if($scopes.Count -ne 1){throw 'Expected exactly one isolated native Settings fixture directory.'}
            $ownedNative=@(
                (Join-Path $scopes[0].FullName 'Spike4Host.exe'),
                (Join-Path $scopes[0].FullName 'Spike4Settings.exe'),
                (Join-Path $scopes[0].FullName 'Spike4UiaProbe.dll')
            )
            $rootNames=@('spike4host.exe','spike4settings.exe')
        }
    }
} catch { $runtimeError=$_.Exception.Message }
finally {
    $stop=(& $trace --stop $name | Out-String)
    $rc=$LASTEXITCODE
    Say ($stop.Trim())
    if($rc -ne 0 -or $stop -notmatch 'eventsLost=0 logBuffersLost=0 realTimeBuffersLost=0 buffersWritten=[1-9]') {
        throw 'The owned ETW session could not prove complete recording; do not infer zero browser usage.'
    }
}
if($runtimeError){throw "Actual checked-out functionality failed under observation: $runtimeError"}
$decode=(& $trace --read $etl $parsed | Out-String);$rc=$LASTEXITCODE
Say ($decode.Trim())
if($rc -ne 0 -or $decode -notmatch 'code=0 eventsLost=0 buffersLost=0 starts=[1-9]\d* stops=\d+ imageLoads=[1-9]\d* decodeErrors=0') {
    throw 'The recorded ETW file could not be decoded without lost/unsupported records.'
}
if(!(Test-Path -LiteralPath $runOutput -PathType Leaf)) {throw 'Missing actual prototype activity transcript.'}
$verifiedText=Get-Content -LiteralPath $runOutput -Raw
switch($Case) {
    'spike2-native' {
        Good ($verifiedText.Contains('real own HWND renders') -and $verifiedText.Contains('native reader found the exact separate synthetic media title') -and $verifiedText.Contains('actually painted both colors')) 'exact Spike 2 renders a real own HWND and reads back the separate synthetic media session'
    }
    'spike4-settings' {
        Good ($verifiedText.Contains('native UIA named Memo/Edit') -and $verifiedText.Contains('Enter updated the other process') -and $verifiedText.Contains('UI_EXIT_KERNEL_CODE=0')) 'exact Spike 4 exercises real native UIA and the settings write reaches the other process'
    }
}
$rows=@(Import-Csv -Delimiter ([char]9) -Path $parsed -Header Kind,Tick,Pid,Parent,Name,FocusMarker | ForEach-Object {
    [pscustomobject]@{Kind=$_.Kind;Tick=[long]$_.Tick;Pid=[int]$_.Pid;Parent=[int]$_.Parent;Name=$_.Name;FocusMarker=[int]$_.FocusMarker}
})
Good (@($rows | Where-Object { $_.Kind -eq 'S' -and $_.Pid -eq $parentPid -and $_.Name -eq 'spike5ownedtrace.exe' }).Count -eq 1) 'ETW sees the canary parent start'
Good (@($rows | Where-Object { $_.Kind -eq 'S' -and $_.Pid -eq $childPid -and $_.Parent -eq $parentPid }).Count -eq 1) 'ETW sees the genuine short-lived canary child and its parent PID'
Good (@($rows | Where-Object { $_.Kind -eq 'I' -and $_.Pid -eq $parentPid -and $_.Name -eq 'audittransientsentinel.dll' }).Count -ge 1) 'ETW sees a canary DLL loaded dynamically and freed immediately, not a module-poll guess'

# Preserve process generations and parent lifetimes, rather than treating a PID reused later as an owned child.
$allProc=@($rows | Where-Object { $_.Kind -eq 'S' -or $_.Kind -eq 'X' } | Sort-Object Tick)
$live=@{};$priorStop=@{};$owned=[System.Collections.Generic.List[object]]::new()
foreach($r in $allProc) {
    if($r.Kind -eq 'X') {
        if($live.ContainsKey($r.Pid)) {
            $info=$live[$r.Pid];$info.Stop=$r.Tick
            $live.Remove($r.Pid)
        }
        $priorStop[$r.Pid]=$r.Tick;continue
    }
    $owner=''
    $isRoot=$rootNames -contains $r.Name
    if($isRoot){$owner=$r.Name}
    elseif($live.ContainsKey($r.Parent)){$owner=$live[$r.Parent].Owner}
    $before=if($priorStop.ContainsKey($r.Pid)){[Math]::Max([long]$priorStop[$r.Pid]+1,$r.Tick-10000000L)}else{$r.Tick-10000000L}
    $state=[pscustomobject]@{Name=$r.Name;Pid=$r.Pid;Parent=$r.Parent;Begin=$r.Tick;Earliest=$before;Stop=[long]::MaxValue;Owner=$owner;Root=$isRoot}
    # Even non-owned live parents are retained privately to avoid giving their children misleading attribution.
    $live[$r.Pid]=$state
    if($owner){$owned.Add($state)}
}
$rootOwned=@($owned | Where-Object Root)
$kids=@($owned | Where-Object { !$_.Root })
if($Case -eq 'spike2-native') {
    Good (@($rootOwned | Where-Object Name -eq 'melosv2spike2.exe').Count -eq 2 -and
        @($rootOwned | Where-Object Name -eq 'melosv2mediafixture.exe').Count -eq 1) 'traced both actual NativeAOT runs and one separate fixture process'
} else {
    Good (@($rootOwned | Where-Object Name -eq 'spike4settings.exe').Count -ge 6 -and
        @($rootOwned | Where-Object Name -eq 'spike4host.exe').Count -ge 1) 'traced the real native Settings and IPC host lifetimes'
}
$moduleEvents=@($rows | Where-Object Kind -eq 'I' | Group-Object -AsHashTable -Property Pid)[0]
$seen=@(foreach($proc in $owned){
    $per=@($moduleEvents[$proc.Pid] | Where-Object { $_ -and $_.Tick -ge $proc.Earliest -and $_.Tick -le $proc.Stop } | ForEach-Object Name | Sort-Object -Unique)
    [pscustomobject]@{image=$proc.Name;owner=$proc.Owner;pid=$proc.Pid;root=$proc.Root;loadedModules=$per}
})
foreach($p in $seen){Good ($p.loadedModules.Count -gt 0) "loader events actually observed for $($p.image) PID $($p.pid)"}
$uniqueModules=@($seen.loadedModules | Sort-Object -Unique)
if($Case -eq 'spike2-native') {
    Good ($uniqueModules -contains 'melosv2native.dll' -and $uniqueModules -contains 'dwrite.dll') 'actual tested process mapped the native shim and DirectWrite'
} else {
    Good ($uniqueModules -contains 'uiautomationcore.dll') 'actual native Settings mapped Windows UI Automation'
}
$static=@(foreach($file in $ownedNative) {
    if(!(Test-Path -LiteralPath $file -PathType Leaf)){throw 'Expected built prototype PE was not found.'}
    $imports=@(& dumpbin.exe /IMPORTS /DEPENDENTS $file); NativeExit 'read PE imports including delayed imports'
    $deps=@($imports | ForEach-Object { if($_ -match '^\s+([A-Za-z0-9_.-]+\.dll)\s*$') { $Matches[1].ToLowerInvariant() } } | Sort-Object -Unique)
    if(!$deps.Count){throw 'No PE import names decoded for a tested prototype binary.'}
    [pscustomobject]@{image=[IO.Path]::GetFileName($file);sha256=(Get-FileHash -LiteralPath $file).Hash;directOrDelayImports=$deps}
})
$browserModules=@($uniqueModules | Where-Object { $_ -match $schema })
$browserChildren=@($kids | ForEach-Object Name | Where-Object { $_ -match $schema } | Sort-Object -Unique)
$browserImports=@($static.directOrDelayImports | Where-Object { $_ -match $schema } | Sort-Object -Unique)
$result=[ordered]@{
    mode=$Case;commit=$head;os=$os.Caption;build=$os.Version; ETW=$decode.Trim();ETWstop=$stop.Trim();
    dynamicLoadPositive=$true;shortLivedChildPositive=$true; functionsVerified=$true;
    prototypeRootProcesses=$rootOwned.Count;descendants=$kids.Count;
    ownedProcessEvidence=$seen;peImports=$static;
    browserModuleMatches=$browserModules;browserChildMatches=$browserChildren;browserImportMatches=$browserImports;
}
$result | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $evidence 'result.json') -Encoding utf8
Say "Scoped actual runs=$($rootOwned.Count), descendants=$($kids.Count), distinct loaded images=$($uniqueModules.Count), PE import tables=$($static.Count). Browser module matches=$($browserModules.Count); child matches=$($browserChildren.Count); direct/delayed import matches=$($browserImports.Count)."
Good (!$browserModules.Count -and !$browserChildren.Count -and !$browserImports.Count) 'no identified browser runtime in the exercised owned paths'
Say 'Only named runtime families, the exact tested builds/paths, observed in-process modules and their actual descendants; not a proof about all Windows, future paths, or unrelated broker processes.'
