# One-click build and relaunch script for AFMediaBar
[CmdletBinding()]

param(
    [switch]$SkipPublish,
    [string]$PublishPath = '',
    [string]$RollbackManifest = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($PublishPath)) {
    $PublishPath = Join-Path $repoRoot 'artifacts\publish'
}
$projectPath = Join-Path $repoRoot 'src\AFMediaBar\AFMediaBar.csproj'
$targetExe = Join-Path $env:LOCALAPPDATA 'Programs\AFMediaBar\AFMediaBar.exe'

$targetDir = Split-Path -Parent $targetExe
$PublishPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PublishPath)
if ($PublishPath.TrimEnd('\') -eq $targetDir) { throw 'Publish into a separate directory first.' }

if (-not $SkipPublish) {
    Write-Host "Publishing single-file release..." -ForegroundColor Cyan
    & dotnet publish $projectPath -c Release -r win-x64 --self-contained true -p:BuildInParallel=false -o $publishPath -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
}

# Install only a complete copy. Back up files in the same volume until startup has been confirmed.
function Test-MelosPayload([string]$Directory) {
    $image = Get-Item -LiteralPath (Join-Path $Directory 'AFMediaBar.exe')
    if ($image.PSIsContainer -or $image.Length -eq 0) { throw 'The published executable is missing or empty.' }
    $listener = Join-Path $Directory 'Melos.PlayerLink.exe'
    if ([IO.File]::Exists($listener)) {
        if ((Get-Item -LiteralPath $listener).Length -eq 0) { throw 'The player listener is empty.' }
    } elseif (!$RollbackManifest) { throw 'The player listener is missing.' }
    & (Join-Path $repoRoot 'installer\verify-native-runtime.ps1') -PublishDir $Directory
    if ($RollbackManifest) {
        if (!$SkipPublish) { throw 'Rollback requires a prebuilt payload.' }
        $expected = @{}
        foreach ($entry in Get-Content -LiteralPath $RollbackManifest -Raw | ConvertFrom-Json) {
            $expected[$entry.Relative.Replace('/', '\')] = $entry.SHA256
        }
        foreach ($item in Get-ChildItem -LiteralPath $Directory -Recurse -Force -File) {
            $relative = $item.FullName.Substring($Directory.TrimEnd('\').Length + 1)
            if ($expected[$relative] -ne (Get-FileHash -LiteralPath $item.FullName).Hash) { throw "Invalid rollback file: $relative" }
            $expected.Remove($relative)
        }
        if ($expected.Count) { throw 'Incomplete rollback payload.' }
    } else {
        & (Join-Path $repoRoot 'installer\verify-focus-assets.ps1') -PublishDir $Directory
    }
}

function Start-InstalledMelos {
    # A build host may run on a private desktop. Local player controls need Explorer's desktop.
    $startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{
        WinstationDesktop = 'WinSta0\Default'
    }
    $launch = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
        CommandLine = ('"{0}"' -f $targetExe)
        CurrentDirectory = $targetDir
        ProcessStartupInformation = $startup
    }
    if ($launch.ReturnValue -ne 0) { throw "Launch failed with Win32_Process error $($launch.ReturnValue)." }
    Start-Sleep -Milliseconds 1200
    $started = Get-Process -Id $launch.ProcessId -ErrorAction Stop
    if ($started.Path -ne $targetExe) { throw 'The installed executable did not start.' }
    $started | Select-Object Id, ProcessName, Path, StartTime
}

$PublishPath = (Resolve-Path -LiteralPath $PublishPath).Path
Test-MelosPayload $PublishPath
[void][IO.Directory]::CreateDirectory($targetDir)
$transaction = Join-Path $targetDir ('.melos-install-' + [Guid]::NewGuid().ToString('N'))
$staging = Join-Path $transaction 'payload'
$previous = Join-Path $transaction 'previous'
$keepBackups = $false
$restartPrevious = $false
$applied = [System.Collections.Generic.Stack[object]]::new()
try {
    $inputs = @(
        Get-ChildItem -LiteralPath (Join-Path $PublishPath 'Assets\Focus') -File -Recurse
        # Carry notices with the payload. Rollback archives can predate these files.
        foreach ($notice in @('COPYING', 'LICENSE', 'THIRD-PARTY-NOTICES-GradFlow.txt',
                'Licenses\OFL-Inter.txt', 'Licenses\OFL-NotoSansSC.txt',
                'Licenses\Dependency-LICENSES.txt', 'Licenses\Lyricify-LICENSE.txt', 'Licenses\WebView2-LICENSE.txt', 'Licenses\WebView2-NOTICE.txt')) {
            $sourceNotice = Join-Path $PublishPath $notice
            if ([IO.File]::Exists($sourceNotice)) { Get-Item -LiteralPath $sourceNotice }
        }
        # Older test payloads keep their icon in the executable and remain usable for rollback.
        $desktopMark = Join-Path $PublishPath 'Assets\Melos-Shortcut.ico'
        if ([IO.File]::Exists($desktopMark)) { Get-Item -LiteralPath $desktopMark }
        Get-ChildItem -LiteralPath $PublishPath -Filter '*.dll' -File
        $listener = Join-Path $PublishPath 'Melos.PlayerLink.exe'
        if ([IO.File]::Exists($listener)) { Get-Item -LiteralPath $listener }
        Get-Item -LiteralPath (Join-Path $PublishPath 'AFMediaBar.exe')
    )
    $plan = foreach ($file in $inputs) {
        $relative = $file.FullName.Substring($PublishPath.TrimEnd('\').Length + 1)
        $candidate = Join-Path $staging $relative
        $backup = Join-Path $previous $relative
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($candidate))
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($backup))
        [IO.File]::Copy($file.FullName, $candidate)
        [pscustomobject]@{
            Candidate = $candidate
            Backup = $backup
            Target = Join-Path $targetDir $relative
            Replacing = $false
        }
    }
    Test-MelosPayload $staging
    $waiting = @(Get-Process -Name 'Melos.PlayerLink' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq (Join-Path $targetDir 'Melos.PlayerLink.exe') -and $_.SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId })
    if ($waiting.Count) {
        $stop = $null
        if ([Threading.EventWaitHandle]::TryOpenExisting('Local\Melos.PlayerLink.Stop', [ref]$stop)) {
            try { [void]$stop.Set() } finally { $stop.Dispose() }
        }
        foreach ($process in $waiting) {
            if (!$process.WaitForExit(3000)) { throw 'The player listener is still in use.' }
        }
    }
    Write-Host "Closing the installed AFMediaBar..." -ForegroundColor Yellow
    $running = @(Get-Process AFMediaBar -ErrorAction SilentlyContinue)
    foreach ($candidate in $running) {
        if (!$candidate.HasExited -and !$candidate.Path) { throw 'Cannot confirm the running Melos path. Close the elevated instance and retry.' }
    }
    # BUG-1462. The UI owns any same-executable menu workers in a private job.
    # Shut down the older owner first so each worker can withdraw with the host.
    foreach ($instance in @($running | Where-Object Path -eq $targetExe | Sort-Object StartTime)) {
        if ($instance.HasExited) { continue }
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        try { $exitName = "Local\Melos.$($identity.User.Value).ExitForUpdate.$($instance.Id)" }
        finally { $identity.Dispose() }
        [Threading.EventWaitHandle]$request = $null
        if ([Threading.EventWaitHandle]::TryOpenExisting($exitName, [ref]$request)) {
            try { [void]$request.Set() }
            finally { $request.Dispose() }
            if (!$instance.WaitForExit(15000)) {
                throw 'Melos is still running. Check for unsaved preferences and retry. No files have been replaced.'
            }
        } else {
            # Before the exit signal was added, only the hidden host could close all of Melos.
            $requested = $false
            if ($instance.Threads.Count -gt 0) {
                if (!('Melos.Development.LegacyMelosHost' -as [type])) {
                    Add-Type -Path (Join-Path $PSScriptRoot 'LegacyMelosHost.cs')
                }
                $requested = [Melos.Development.LegacyMelosHost]::RequestExit($instance)
            }
            if (!$requested -and !$instance.HasExited) { $requested = $instance.CloseMainWindow() }
            if (!$instance.HasExited -and (!$requested -or !$instance.WaitForExit(15000))) {
                throw 'The earlier build is still running. Choose Exit from the Melos tray menu and retry.'
            }
        }
        $restartPrevious = $true
    }

    Write-Host "Updating $targetExe and its runtime files..." -ForegroundColor Cyan
    # BUG-554. Only retire the exact DLL shipped with V1.4 through V1.4.2, and restore it if startup fails.
    $retired = Join-Path $targetDir 'MicaWPFRuntimeComponent.dll'
    if ([IO.File]::Exists($retired) -and ![IO.File]::Exists((Join-Path $staging 'MicaWPFRuntimeComponent.dll'))) {
        try {
            if ((Get-FileHash -LiteralPath $retired -Algorithm SHA256).Hash -eq 'E254C3AE0AAF363732EB792069345B290A6425E444CFC20B6F48970D21D1E143') {
                $backup = Join-Path $previous 'MicaWPFRuntimeComponent.dll'
                [IO.File]::Move($retired, $backup)
                $applied.Push([pscustomobject]@{ Target = $retired; Backup = $backup; Replacing = $true })
            }
        } catch {
            Write-Warning "Could not retire the old Melos runtime. $($_.Exception.Message)"
        }
    }
    foreach ($item in $plan) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($item.Target))
        $item.Replacing = [IO.File]::Exists($item.Target)
        if ($item.Replacing) {
            [IO.File]::Replace($item.Candidate, $item.Target, $item.Backup)
        } else {
            [IO.File]::Move($item.Candidate, $item.Target)
        }
        $applied.Push($item)
    }
    Start-InstalledMelos
} catch {
    $originalFailure = $_
    $recoveryErrors = [System.Collections.Generic.List[string]]::new()
    while ($applied.Count) {
        $item = $applied.Pop()
        try {
            if ($item.Replacing) {
                if ([IO.File]::Exists($item.Target)) {
                    [IO.File]::Replace($item.Backup, $item.Target, [NullString]::Value)
                } else {
                    [IO.File]::Move($item.Backup, $item.Target)
                }
            } else {
                # This file did not exist before this update.
                if (Test-Path -LiteralPath $item.Target -PathType Leaf) {
                    Remove-Item -LiteralPath $item.Target -Force
                }
            }
        } catch { $recoveryErrors.Add("$($item.Target): $($_.Exception.Message)") }
    }
    if ($recoveryErrors.Count) {
        $keepBackups = $true
        throw "$originalFailure Rollback incomplete. Recovery files: $previous. $($recoveryErrors -join ' / ')"
    }
    if ($restartPrevious) {
        try { Start-InstalledMelos | Out-Null }
        catch { throw "$originalFailure Restored the original files, but could not restart Melos: $_" }
    }
    throw $originalFailure
} finally {
    if (!$keepBackups -and (Test-Path -LiteralPath $transaction -PathType Container)) {
        $resolved = (Resolve-Path -LiteralPath $transaction).Path
        if ([IO.Path]::GetDirectoryName($resolved) -eq $targetDir -and
            [IO.Path]::GetFileName($resolved) -match '^\.melos-install-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Continue
        }
    }
}
