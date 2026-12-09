param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'This install test must run on a disposable GitHub-hosted Windows runner.'
}
$candidate = Join-Path $env:RUNNER_TEMP 'melos-music-only-source'
git clone --depth 1 --branch fix/melos-desktop-20261210 https://github.com/Yourkaikai/Melos.git $candidate
if ($LASTEXITCODE) { throw 'Unable to check out the music-only candidate' }
Set-Location -LiteralPath $candidate
if ((git rev-parse HEAD) -ne '94d4f2ea9a9e6c3e769abd2d0c9dc830dee98db1') { throw 'Unexpected candidate commit' }
$sdk = dotnet --version
if ($LASTEXITCODE) {
    $sdkInstall = Join-Path $env:RUNNER_TEMP 'dotnet-install.ps1'
    $sdkRoot = Join-Path $env:RUNNER_TEMP 'melos-dotnet'
    Invoke-WebRequest 'https://dot.net/v1/dotnet-install.ps1' -OutFile $sdkInstall
    & $sdkInstall -Version 10.0.202 -InstallDir $sdkRoot
    $env:PATH = "$sdkRoot;$env:PATH"
    $env:DOTNET_ROOT = $sdkRoot
}
.\installer\build-installer.ps1 -EnsureIscc
New-Item -ItemType Directory -Path $Evidence -Force | Out-Null
$evidencePath = Join-Path $Evidence 'music-only-upgrade.txt'
Start-Transcript -Path $evidencePath
$ErrorActionPreference = 'Stop'
$root = Join-Path $env:RUNNER_TEMP 'melos-upgrade'
$target = Join-Path $root 'Melos'
$profile = Join-Path $root 'profile'
New-Item -ItemType Directory -Path $profile -Force | Out-Null
$env:AFMEDIABAR_DATA_DIR = $profile
$stable = Join-Path $root 'stable.exe'
Invoke-WebRequest 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-Setup-V1.4.2.exe' -OutFile $stable
if ((Get-FileHash $stable).Hash -ne '5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1') { throw 'Stable installer hash is not the official V1.4.2 asset' }
$argsCommon = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CURRENTUSER','/TASKS=""')
function Install-Melos($setup, [string[]]$arguments) {
  $p = Start-Process -FilePath $setup -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
  if ($p.ExitCode) { throw "Installer ended with $($p.ExitCode)" }
}
$exe = Join-Path $target 'AFMediaBar.exe'
Install-Melos $stable ($argsCommon + @("/DIR=`"$target`""))
if (!(Test-Path -LiteralPath $exe)) { throw 'Stable baseline did not install to the intended temporary directory' }
$settings = Join-Path $profile 'settings.json'
'{"schemaVersion":2,"behavior":{"launchAtStartup":false,"autoUpdateEnabled":false}}' | Set-Content -Encoding utf8 $settings
$settingsHash = (Get-FileHash $settings).Hash
$before = (Get-FileHash $exe).Hash
$setup = @(Get-ChildItem .\artifacts -Filter 'Melos-Setup-*.exe' -File)[0].FullName
Install-Melos $setup $argsCommon
$after = (Get-FileHash $exe).Hash
$expected = (Get-FileHash .\artifacts\publish\AFMediaBar.exe).Hash
if ($after -ne $expected -or $before -eq $after) { throw 'The same installed location did not receive the validated new payload' }
if ((Get-FileHash $settings).Hash -ne $settingsHash) { throw 'The installer modified the user settings' }
$record = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{7C1B9E4C-5B2A-4E7E-9F1D-3A6C2E8B45D1}_is1'
if ([IO.Path]::GetFullPath($record.InstallLocation).TrimEnd('\') -ne $target) { throw 'Updated installation registration did not retain the baseline location' }
$melos = Start-Process -FilePath $exe -WorkingDirectory $target -WindowStyle Hidden -PassThru
try {
  Start-Sleep -Seconds 8
  if ($melos.HasExited) { throw "Upgraded Melos process exited with $($melos.ExitCode)" }
  $log = Join-Path $profile 'logs\app.log'
  if (!(Test-Path -LiteralPath $log) -or !(Select-String -LiteralPath $log -SimpleMatch 'session start' -Quiet)) { throw 'No application startup evidence' }
  Write-Host "Upgrade replaces the same install, preserves settings before startup, and launches successfully. Payload: $after"
} finally {
  if (!$melos.HasExited) { Stop-Process -Id $melos.Id }
}
Stop-Transcript
