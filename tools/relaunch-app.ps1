# One-click build and relaunch script for AFMediaBar
[CmdletBinding()]

param(
    [switch]$SkipPublish,
    [string]$PublishPath = ''
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($PublishPath)) {
    $PublishPath = Join-Path $repoRoot 'artifacts\publish'
}
$projectPath = Join-Path $repoRoot 'src\AFMediaBar\AFMediaBar.csproj'
$targetExe = Join-Path $env:LOCALAPPDATA 'Programs\AFMediaBar\AFMediaBar.exe'

if (-not $SkipPublish) {
    Write-Host "Publishing single-file release..." -ForegroundColor Cyan
    & dotnet publish $projectPath -c Release -r win-x64 --self-contained true -p:BuildInParallel=false -o $publishPath -v q --nologo
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
}


$publishedExe = Get-Item -LiteralPath (Join-Path $PublishPath 'AFMediaBar.exe')
if ($publishedExe.Length -eq 0) { throw 'The published executable is empty.' }
$publishedDlls = @(Get-ChildItem -LiteralPath $PublishPath -Filter '*.dll' -File)
foreach ($requiredDll in @('wpfgfx_cor3.dll', 'WebView2Loader.dll')) {
    if (-not ($publishedDlls | Where-Object { $_.Name -ieq $requiredDll })) {
        throw "Required sibling native runtime DLL '$requiredDll' is missing from '$PublishPath'."
    }
}
$focusAssets = Join-Path $PublishPath 'Assets\Focus'
if (!(Test-Path -LiteralPath (Join-Path $focusAssets 'focus.html') -PathType Leaf)) {
    throw 'The published focus lyrics page is missing.'
}

Write-Host "Closing the installed AFMediaBar..." -ForegroundColor Yellow
foreach ($instance in @(Get-Process AFMediaBar -ErrorAction SilentlyContinue | Where-Object Path -eq $targetExe)) {
    if (!$instance.HasExited -and !($instance.CloseMainWindow() -and $instance.WaitForExit(7000))) {
        if (!$instance.HasExited) { $instance.Kill(); $instance.WaitForExit() }
    }
}

Write-Host "Updating binary and native runtime DLLs in $targetExe..." -ForegroundColor Cyan
$targetDir = Split-Path -Parent $targetExe
New-Item -ItemType Directory -Path $targetDir -Force | Out-Null
$installedAssets = Join-Path $targetDir 'Assets'
New-Item -ItemType Directory -Path $installedAssets -Force | Out-Null
Copy-Item -LiteralPath $focusAssets -Destination $installedAssets -Recurse -Force

# Sync sibling native runtime DLLs alongside AFMediaBar.exe (atomic per-file replace + prune stale DLLs).
$expectedDllNames = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($dll in $publishedDlls) {
    [void]$expectedDllNames.Add($dll.Name)
    $destDll = Join-Path $targetDir $dll.Name
    $stagedDll = Join-Path $targetDir ([IO.Path]::GetRandomFileName())
    try {
        Copy-Item -LiteralPath $dll.FullName -Destination $stagedDll
        if ([IO.File]::Exists($destDll)) {
            [IO.File]::Replace($stagedDll, $destDll, [NullString]::Value)
        } else {
            [IO.File]::Move($stagedDll, $destDll)
        }
    } finally {
        if ([IO.File]::Exists($stagedDll)) { [IO.File]::Delete($stagedDll) }
    }
}
foreach ($existingDll in @(Get-ChildItem -LiteralPath $targetDir -Filter '*.dll' -File -ErrorAction SilentlyContinue)) {
    if (-not $expectedDllNames.Contains($existingDll.Name)) {
        Remove-Item -LiteralPath $existingDll.FullName -Force
    }
}

# Publish the new image in one step so a failed copy leaves the installed executable intact.
$stagedExe = Join-Path $targetDir ([IO.Path]::GetRandomFileName())
try {
    Copy-Item -LiteralPath $publishedExe.FullName -Destination $stagedExe
    if ([IO.File]::Exists($targetExe)) {
        [IO.File]::Replace($stagedExe, $targetExe, [NullString]::Value)
    } else {
        [IO.File]::Move($stagedExe, $targetExe)
    }
} finally {
    if ([IO.File]::Exists($stagedExe)) { [IO.File]::Delete($stagedExe) }
}

Write-Host "Launching new version via WMI..." -ForegroundColor Green
# A build host can run on a private desktop. The media bar needs the same
# interactive desktop as Explorer and the player's window for local controls and timing.
$startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{
    WinstationDesktop = 'WinSta0\Default'
}
$launch = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
    CommandLine = ('"{0}"' -f $targetExe)
    CurrentDirectory = (Split-Path -Parent $targetExe)
    ProcessStartupInformation = $startup
}
if ($launch.ReturnValue -ne 0) { throw "Launch failed with Win32_Process error $($launch.ReturnValue)." }
Start-Sleep -Milliseconds 1200
$started = Get-Process -Id $launch.ProcessId -ErrorAction Stop
if ($started.Path -ne $targetExe) { throw 'The installed executable did not start.' }
$started | Select-Object Id, ProcessName, Path, StartTime
