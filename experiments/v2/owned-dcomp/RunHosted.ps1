[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This test may run only in a disposable GitHub-hosted Windows desktop.'
}
$work=Join-Path $env:RUNNER_TEMP 'melos-v2-owned-dcomp-private'
$logs=Join-Path $env:RUNNER_TEMP 'melos-v2-owned-dcomp-evidence'
New-Item -ItemType Directory -Path $work,$logs | Out-Null
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs=(& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1)
if (!$vs) { throw 'Visual Studio desktop x64 compiler is absent.' }
& (Join-Path $vs 'Common7\Tools\Launch-VsDevShell.ps1') -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
$cl=(Get-Command cl.exe).Source
$os=Get-CimInstance Win32_OperatingSystem
$info="Windows $($os.Caption) $($os.Version), image $env:ImageOS/$env:ImageVersion, session $((Get-Process -Id $PID).SessionId), MSVC $((Get-Item -LiteralPath $cl).VersionInfo.FileVersion), SDK $env:WindowsSDKVersion, checked-out commit $env:GITHUB_SHA."
Write-Host $info
$info | Set-Content -LiteralPath (Join-Path $logs 'build.txt') -Encoding utf8
$info | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
$exe=Join-Path $work 'OwnedDcompSpike.exe'
Push-Location $work
try {
    $arguments=@('/nologo','/O2','/MT','/EHsc','/std:c++20','/DUNICODE','/D_UNICODE','/D_WIN32_WINNT=0x0A00','/DWINVER=0x0A00',
        (Join-Path $PSScriptRoot 'OwnedDcompSpike.cpp'),'/link','/MACHINE:X64','/INCREMENTAL:NO',('/OUT:'+$exe),
        'd3d11.lib','d2d1.lib','dcomp.lib','dwmapi.lib','user32.lib','gdi32.lib','ole32.lib','windowscodecs.lib')
    & $cl @arguments | Tee-Object -FilePath (Join-Path $logs 'build.txt') -Append
    if ($LASTEXITCODE -ne 0) { throw "MSVC failed with $LASTEXITCODE." }
    & $exe $logs | Tee-Object -FilePath (Join-Path $logs 'run.txt')
    if ($LASTEXITCODE -ne 0) { throw "Owned DComp proof did not pass; run status $LASTEXITCODE. See the diagnostic before assuming a rendered image." }
    Get-Content -LiteralPath (Join-Path $logs 'run.txt') | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
} finally { Pop-Location }
