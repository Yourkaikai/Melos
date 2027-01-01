# BUG-147. Real file locks and replacements, fake application/WMI. Never touch the live profile.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fixtures = [IO.Directory]::CreateTempSubdirectory('MelosRelaunch-')
$priorProfile = $env:LOCALAPPDATA
$focus = @('focus.html', 'interface-text.js', 'viewer.js', 'stage.css', 'sea\water.mp4', 'sea\water-4k.mp4', 'atmosphere\mist-loop.mp4')
$project = 'src\AFMediaBar\AFMediaBar.csproj'
[xml]$xml = Get-Content -LiteralPath (Join-Path $root $project) -Raw -Encoding UTF8
$native = @($xml.SelectNodes('/Project/ItemGroup/MelosNativeRuntime') | ForEach-Object { $_.Include })
$listener = 'Melos.PlayerLink.exe'
$files = @('AFMediaBar.exe', $listener) + $native + @($focus | ForEach-Object { "Assets\Focus\$_" })
$failures = [System.Collections.Generic.List[string]]::new()

function Write-Fixture([string]$path, [string]$content) {
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllText($path, $content)
}

# The process doubles are in the test's child scope even if the caller dot-sources the test.
function Invoke-RelaunchCase([string]$case, [string]$lockedRelative = '') {
    $env:LOCALAPPDATA = Join-Path $fixtures.FullName $case
    $installed = Join-Path $env:LOCALAPPDATA 'Programs\AFMediaBar'
    $published = Join-Path $env:LOCALAPPDATA 'publish'
    $expectedExe = Join-Path $installed 'AFMediaBar.exe'
    $existing = $case -ne 'empty-install'
    $success = $case -in @('success','graceful','parked-worker','retired-runtime','unrelated-runtime','legacy-rollback')
    foreach ($name in $files) {
        if ($name -ne $listener -or $case -notin @('no-listener','legacy-rollback')) {
            Write-Fixture (Join-Path $published $name) "new $name"
        }
        if ($existing -and !($case -eq 'mixed-install' -and $name -eq $native[0])) { Write-Fixture (Join-Path $installed $name) "old $name" }
    }
    # BUG-1437. Only a verified older rollback may omit the companion executable.
    if ($case -eq 'empty-listener') { Write-Fixture (Join-Path $published $listener) '' }
    $options = @{}
    if ($case -eq 'legacy-rollback') {
        $options.RollbackManifest = Join-Path $env:LOCALAPPDATA 'integrity.json'
        Get-ChildItem -LiteralPath $published -File -Recurse | ForEach-Object {
            [pscustomobject]@{
                Relative = [IO.Path]::GetRelativePath($published, $_.FullName)
                SHA256 = (Get-FileHash -LiteralPath $_.FullName).Hash
            }
        } | ConvertTo-Json | Set-Content -LiteralPath $options.RollbackManifest
    }
    Write-Fixture (Join-Path $installed 'settings.json') 'user preferences'
    Write-Fixture (Join-Path $installed 'unrelated.dll') 'unmanaged by this installer'
    if ($case -eq 'stale-runtime') {
        Write-Fixture (Join-Path $published 'MicaWPFRuntimeComponent.dll') 'retired runtime'
    }
    $oldRuntime = Join-Path $installed 'MicaWPFRuntimeComponent.dll'
    $knownRuntime = $case -in @('retired-runtime','launch','early-exit','executable')
    if ($knownRuntime) { Write-Fixture $oldRuntime 'old Melos runtime' }
    if ($case -eq 'unrelated-runtime') { Write-Fixture $oldRuntime 'other runtime' }
    $trace = @{ Closed = 0; Launched = 0; RecoveryLock = $null; Signal = $null }
    function Get-Process {
        [CmdletBinding()] param([string]$Name, [int]$Id)
        if ($Id) {
            if ($case -eq 'early-exit' -and $trace.Launched -eq 1) { throw 'The new process exited at startup.' }
            return [pscustomobject]@{ Id = $Id; Path = $expectedExe }
        }
        if ($Name -ne 'AFMediaBar' -or !$existing -or $trace.Closed -gt 0) { return }
        $process = [pscustomobject]@{ Path = $expectedExe; HasExited = $false; Id = $PID; StartTime = [datetime]::Today }
        $process | Add-Member ScriptMethod CloseMainWindow {
            if ($trace.Signal) { throw 'Do not close a settings window to exit the process' }
            $trace.Closed++
            $this.HasExited = $true
            return $true
        }
        $process | Add-Member ScriptMethod WaitForExit {
            if ($trace.Signal) {
                if (!$trace.Signal.WaitOne(0)) { throw 'Host signal missing' }
                if ($case -eq 'unsaved') { return $false }
                $trace.Closed++
                $this.HasExited = $true
                if ($case -eq 'parked-worker') { $trace.Worker.HasExited = $true }
            }
            return $true
        }
        if ($case -eq 'parked-worker') {
            # Return the newer, non-interactive process first, as can happen after PID reuse.
            $trace.Worker = [pscustomobject]@{
                Path = $expectedExe; HasExited = $false; Id = 0; StartTime = [datetime]::Today.AddMinutes(1)
                Threads = @()
            }
            $trace.Worker | Add-Member ScriptMethod CloseMainWindow { throw 'Do not close a worker as a legacy app' }
            return @($trace.Worker, $process)
        }
        return $process
    }
    function New-CimInstance { param($ClassName, [switch]$ClientOnly, $Property) return $Property }
    function Invoke-CimMethod {
        param($ClassName, $MethodName, $Arguments)
        if ($Arguments.CurrentDirectory -ne $installed -or $Arguments.CommandLine -ne ('"{0}"' -f $expectedExe)) {
            throw 'Unexpected launch path'
        }
        $trace.Launched++
        if ($trace.Launched -eq 1 -and $case -in @('launch', 'empty-install', 'recovery-lock')) {
            if ($case -eq 'recovery-lock') {
                $trace.RecoveryLock = [IO.File]::Open((Join-Path $installed $native[0]), 'Open', 'Read', 'None')
            }
            return @{ReturnValue=31}
        }
        return @{ReturnValue=0; ProcessId=12345}
    }
    function Start-Sleep { param($Milliseconds) }
    $held = $null
    $failure = $null
    try {
        if ($case -in @('graceful','parked-worker','unsaved')) {
            $user = [Security.Principal.WindowsIdentity]::GetCurrent()
            try { $eventName = "Local\Melos.$($user.User.Value).ExitForUpdate.$PID" }
            finally { $user.Dispose() }
            $trace.Signal = [Threading.EventWaitHandle]::new($false,'AutoReset',$eventName)
        }
        if ($lockedRelative) {
            $folder = if ($case -eq 'source') { $published } else { $installed }
            $held = [IO.File]::Open((Join-Path $folder $lockedRelative), 'Open', 'Read', 'None')
        }
        try { & (Join-Path $fixtures.FullName 'tools\relaunch-app.ps1') -SkipPublish -PublishPath $published @options *> $null }
        catch { $failure = $_.Exception.Message }
    } finally {
        if ($trace.Signal) { $trace.Signal.Dispose() }
        if ($held) { $held.Dispose() }
        if ($trace.RecoveryLock) { $trace.RecoveryLock.Dispose() }
    }

    if ($case -eq 'stale-runtime' -and
        ($failure -notmatch 'MicaWPFRuntimeComponent' -or
        (Test-Path -LiteralPath (Join-Path $installed 'MicaWPFRuntimeComponent.dll')) -or
        [IO.File]::ReadAllText((Join-Path $published 'MicaWPFRuntimeComponent.dll')) -ne 'retired runtime')) {
        throw "Stale DLL should be rejected before any copying, closing or cleanup. $failure"
    }
    if ($case -eq 'retired-runtime' -and [IO.File]::Exists($oldRuntime)) { throw 'Retired Melos DLL survived upgrade' }
    if ($knownRuntime -and !$success -and [IO.File]::ReadAllText($oldRuntime) -ne 'old Melos runtime') {
        throw 'Retired DLL not restored on rollback'
    }
    if ($case -eq 'unrelated-runtime' -and [IO.File]::ReadAllText($oldRuntime) -ne 'other runtime') {
        throw 'Unknown DLL with the same name was touched'
    }
    if ($case -eq 'unsaved' -and $failure -notmatch 'unsaved preferences') { throw "Wrong response to veto $failure" }
    if ($case -in @('no-listener','empty-listener') -and $failure -notmatch 'player listener') {
        throw "Expected rejection of an incomplete player listener. $failure"
    }
    if ($success -ne ($null -eq $failure)) { throw "Unexpected update outcome $failure" }
    $bad = @()
    foreach ($name in $files) {
        $path = Join-Path $installed $name
        if (!$existing -or ($case -eq 'mixed-install' -and $name -eq $native[0])) {
            if (Test-Path -LiteralPath $path) { $bad += $name }
            continue
        }
        if ($case -eq 'recovery-lock' -and $name -eq $native[0]) { continue }
        $want = if ($success -and !($case -eq 'legacy-rollback' -and $name -eq $listener)) { "new $name" } else { "old $name" }
        if (![IO.File]::Exists($path) -or [IO.File]::ReadAllText($path) -ne $want) { $bad += $name }
    }
    if ($bad.Count) { throw "Wrong file versions ($($bad.Count)): $($bad -join ', ')" }
    if ([IO.File]::ReadAllText((Join-Path $installed 'settings.json')) -ne 'user preferences' -or
        [IO.File]::ReadAllText((Join-Path $installed 'unrelated.dll')) -ne 'unmanaged by this installer') {
        throw 'Unrelated files changed'
    }
    $recovery = @(Get-ChildItem -LiteralPath $installed -Directory -Force -Filter '.melos-install-*')
    if ($case -eq 'recovery-lock') {
        if ($recovery.Count -ne 1 -or !$failure.Contains($recovery[0].FullName) -or
            [IO.File]::ReadAllText((Join-Path $recovery[0].FullName "previous\$($native[0])")) -ne "old $($native[0])") {
            throw 'Failed rollback must preserve and identify the previous file'
        }
    } elseif ($recovery.Count) { throw 'Staging directory survived a completed transaction' }
    $blocked = $case -in @('source','unsaved','stale-runtime','no-listener','empty-listener')
    $closes = if ($blocked -or $case -eq 'empty-install') {0} else {1}
    $launches = if ($blocked) {0} elseif ($case -in @('launch','early-exit')) {2} else {1}
    if ($trace.Closed -ne $closes -or $trace.Launched -ne $launches) {
        throw "Expected close + launch $closes + $launches, saw $($trace.Closed) + $($trace.Launched). $failure"
    }
    Write-Output "PASS $case"
}

try {
    if (!('Melos.Development.LegacyMelosHost' -as [type])) {
        Add-Type -Path (Join-Path $root 'tools\LegacyMelosHost.cs')
    }
    foreach ($relative in @('tools\relaunch-app.ps1','tools\LegacyMelosHost.cs','installer\verify-native-runtime.ps1','installer\verify-focus-assets.ps1',$project)) {
        $dest = Join-Path $fixtures.FullName $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
        [IO.File]::Copy((Join-Path $root $relative),$dest)
    }
    foreach ($name in $focus) {
        Write-Fixture (Join-Path $fixtures.FullName "src\AFMediaBar\Assets\Focus\$name") "new Assets\Focus\$name"
    }
    # BUG-554. Use the fixture's digest in the disposable script instead of shipping a retired binary.
    $copy = Join-Path $fixtures.FullName 'tools\relaunch-app.ps1'
    $digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('old Melos runtime')))
    [IO.File]::WriteAllText($copy, [IO.File]::ReadAllText($copy).Replace('E254C3AE0AAF363732EB792069345B290A6425E444CFC20B6F48970D21D1E143', $digest))
    $cases = [ordered]@{
        'source' = $native[-1]; 'asset' = 'Assets\Focus\viewer.js'; 'runtime' = $native[-1]
        'executable' = 'AFMediaBar.exe'; 'mixed-install' = 'AFMediaBar.exe'
        'no-listener' = ''; 'empty-listener' = ''; 'listener-lock' = $listener; 'legacy-rollback' = ''
        'launch' = ''; 'early-exit' = ''; 'empty-install' = ''; 'recovery-lock' = ''; 'success' = ''
        'graceful' = ''; 'parked-worker' = ''; 'unsaved' = ''; 'stale-runtime' = ''; 'retired-runtime' = ''; 'unrelated-runtime' = ''
    }
    foreach ($item in $cases.GetEnumerator()) {
        try { Invoke-RelaunchCase $item.Key $item.Value }
        catch { $failures.Add("$($item.Key) -> $($_.Exception.Message)") }
    }
    if ($failures.Count) { $failures | Write-Output; throw "$($failures.Count) relaunch cases failed" }
} finally {
    $env:LOCALAPPDATA = $priorProfile
    $path = (Resolve-Path -LiteralPath $fixtures.FullName).Path
    if ([IO.Path]::GetDirectoryName($path) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($path) -like 'MelosRelaunch-*') {
        Remove-Item -LiteralPath $path -Recurse -Force
    }
}
