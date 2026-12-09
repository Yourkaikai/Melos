$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REPOSITORY -ne 'Yourkaikai/Melos' -or $env:GITHUB_REF -ne 'refs/heads/qa/melos-m0-shortcut-preflight-20261209'){throw 'isolation guard'}
./qa/m0-frozen/validate-inputs.ps1
. ./qa/m0-frozen/read-shortcut-unicode.ps1
$folder=Join-Path $env:RUNNER_TEMP 'melos-preflight-owned'
New-Item -Path $folder -ItemType Directory | Out-Null
$file=Join-Path $folder 'Melos-Setup-V1.4.2.exe'
$dest=Join-Path $folder '回退预检-零安装'
$exe=Join-Path $dest 'AFMediaBar.exe'
$log=Join-Path $folder 'preflight-inno.log'
$env:AFMEDIABAR_DATA_DIR=Join-Path $folder 'synthetic-user-profile'
$rule='Melos-owned-preflight-no-live-feed-'+[Guid]::NewGuid().ToString('N')
try{
  Invoke-WebRequest 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-Setup-V1.4.2.exe' -OutFile $file -MaximumRetryCount 2
  if((Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant() -cne '5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1'){throw 'Official disk bytes differ'}
  New-NetFirewallRule -DisplayName $rule -Direction Outbound -Action Block -Profile Any -Program $exe | Out-Null
  $p=Start-Process -FilePath $file -ArgumentList @('/VERYSILENT','/CURRENTUSER','/SUPPRESSMSGBOXES','/NORESTART',('/DIR="'+$dest+'"'),('/LOG="'+$log+'"')) -PassThru
  if(!$p.WaitForExit(95000) -or $p.ExitCode -ne 0 -or !(Test-Path -LiteralPath $exe -PathType Leaf)){throw 'Control setup not completed'}
  $root=[Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
  $paths=@(Get-ChildItem -LiteralPath $root -Filter Melos.lnk -Recurse -File)
  if($paths.Count -ne 1){throw 'Could not locate unique real official shortcut; not fabricated'}
  $link=$paths[0].FullName
  $legacy=(New-Object -ComObject WScript.Shell).CreateShortcut($link)
  $wide=[MelosUnicodeShortcut]::Read($link)
  $ansiIsExact=[String]::Equals($legacy.TargetPath,$exe,[StringComparison]::OrdinalIgnoreCase)
  $unicodeIsExact=[String]::Equals($wide.Target,$exe,[StringComparison]::OrdinalIgnoreCase)
  [ordered]@{fixtureOnly='official V1.4.2, not the M0 candidate';asciiWscriptMatches=$ansiIsExact;trueUnicodeMatches=$unicodeIsExact;
    asciiObserved=$legacy.TargetPath;nativeObserved=$wide.Target;expected=$exe;hasArgs=![string]::IsNullOrWhiteSpace($wide.Arguments)}|ConvertTo-Json -Compress
  if(!$unicodeIsExact -or ![string]::IsNullOrWhiteSpace($wide.Arguments)){throw 'Native .lnk did not resolve exact Unicode target; no shortcut launched.'}
  $first=Start-Process -FilePath $link -WorkingDirectory $dest -PassThru
  Start-Sleep -Seconds 8
  $owned=@(Get-Process AFMediaBar -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq $exe})
  if($owned.Count -ne 1){throw 'Official real-shell .lnk did not start expected app'}
  $duplicate=Start-Process -FilePath $link -WorkingDirectory $dest -PassThru
  if(!$duplicate -or !$duplicate.WaitForExit(9500) -or $duplicate.ExitCode -ne 0 -or $owned[0].HasExited){throw 'Actual .lnk did not activate the one live instance'}
  & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'uia-settings.ps1') -AppPid $owned[0].Id -Phase recovered-official-v142 -Evidence $folder
  if($LASTEXITCODE -ne 0){throw 'New UIA rollback phase was not accepted or official Settings did not open'}
  Write-Host 'OFFICIAL_CONTROL_LNK_AND_ROLLBACK_UIA_PASS'
}finally{
  Get-Process AFMediaBar -ErrorAction SilentlyContinue|Where-Object {$_.Path -eq $exe}|Stop-Process -ErrorAction SilentlyContinue
  Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue
}
