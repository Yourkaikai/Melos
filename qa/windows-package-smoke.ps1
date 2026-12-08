# Disposable, networked, GitHub-hosted Windows runners only. Never run this on a personal PC.
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('fresh','upgrade','idle-45min')][string]$Scenario)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') { throw 'Disposable GitHub-hosted Windows runner required.' }

$work = Join-Path $env:RUNNER_TEMP ('melos-qa-run-' + [guid]::NewGuid().ToString('N'))
$logs = Join-Path $env:RUNNER_TEMP 'melos-qa-evidence'
New-Item -ItemType Directory -Path $work,$logs | Out-Null
$install = Join-Path $work 'Installed Melos 中文'
$program = Join-Path $install 'AFMediaBar.exe'
$assetRoot = 'https://github.com/Yourkaikai/Melos/releases/download'
function Record([string]$text) {
  Write-Host $text
  $text | Add-Content -LiteralPath (Join-Path $logs 'report.txt') -Encoding utf8
  $text | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
}
function Check([bool]$ok,[string]$message) {
  if (-not $ok) { Record "FAIL: $message"; throw $message }
  Record "PASS: $message"
}
function Fetch([string]$tag,[string]$name,[string]$hash,[long]$size) {
  $out = Join-Path $work $name
  Invoke-WebRequest -Uri "$assetRoot/$tag/$name" -OutFile $out -MaximumRetryCount 2 -RetryIntervalSec 3
  $sum = (Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash
  Check (((Get-Item -LiteralPath $out).Length -eq $size) -and ($sum -eq $hash)) "$name byte size and pinned SHA-256 ($sum)"
  return $out
}
function AssertVersion([string]$file,[version]$want) {
  Check (Test-Path -LiteralPath $file -PathType Leaf) ("payload exists: " + [IO.Path]::GetFileName($file))
  $v = (Get-Item -LiteralPath $file).VersionInfo
  Check (($v.FileMajorPart -eq $want.Major) -and ($v.FileMinorPart -eq $want.Minor) -and ($v.FileBuildPart -eq $want.Build)) ("PE version of " + [IO.Path]::GetFileName($file) + " = $($v.FileVersion), expected $want")
}
function Setup([string]$file,[version]$want,[string]$phase,[bool]$customDir) {
  AssertVersion $file $want
  Record ("Authenticode observed (not assumed): " + (Get-AuthenticodeSignature -LiteralPath $file).Status)
  $argsList = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CURRENTUSER','/NOICONS',('/LOG="' + (Join-Path $logs ($phase+'.log')) + '"'))
  if ($customDir) { $argsList += ('/DIR="' + $install + '"') }
  $p=Start-Process -FilePath $file -ArgumentList $argsList -WindowStyle Hidden -PassThru
  if (-not $p.WaitForExit(180000)) { throw "Timed out in $phase" }
  Check ($p.ExitCode -eq 0) ("$phase installer exit code " + $p.ExitCode)
  AssertVersion $program $want
  Check (Test-Path -LiteralPath (Join-Path $install 'Assets\Focus') -PathType Container) "$phase Focus assets installed"
  $uninstallRoot='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
  $keys=@(Get-ChildItem $uninstallRoot | ForEach-Object { Get-ItemProperty $_.PSPath } | Where-Object { $_.DisplayName -eq 'Melos' })
  Check (($keys.Count -eq 1) -and (([string]$keys[0].InstallLocation).TrimEnd('\') -eq $install)) "$phase exactly one per-user uninstall entry and expected install directory"
}
function Sample([string]$exe,[string]$label,[int]$duration,[int]$interval) {
  $proc=Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden -PassThru
  $timer=[Diagnostics.Stopwatch]::StartNew();$rows=[System.Collections.Generic.List[object]]::new()
  $csv=Join-Path $logs ($label+'-samples.csv');$oldCpu=$null;$oldT=0
  try {
    while ($timer.Elapsed.TotalSeconds -lt $duration -or $rows.Count -eq 0) {
      Start-Sleep -Seconds $interval
      $proc.Refresh()
      if ($proc.HasExited) { throw "$label exited after $([int]$timer.Elapsed.TotalSeconds)s, exit code $($proc.ExitCode); not a successful desktop/idle test." }
      $t=$timer.Elapsed.TotalSeconds;$cpu=$proc.TotalProcessorTime.TotalSeconds
      $percent=if($null -ne $oldCpu){[math]::Round(100*($cpu-$oldCpu)/(($t-$oldT)*[Environment]::ProcessorCount),2)}else{$null}
      $r=[pscustomobject]@{ elapsed=[math]::Round($t,1);privateMiB=[math]::Round($proc.PrivateMemorySize64/1MB,2);workingSetMiB=[math]::Round($proc.WorkingSet64/1MB,2);threads=$proc.Threads.Count;handles=$proc.HandleCount;cpuSeconds=[math]::Round($cpu,2);cpuPctOfHost=$percent;responding=$proc.Responding }
      $rows.Add($r);$r | Export-Csv -LiteralPath $csv -Append -NoTypeInformation
      if ($rows.Count -eq 1 -or $rows.Count%5 -eq 0) { Write-Host ($r | ConvertTo-Json -Compress) }
      $oldCpu=$cpu;$oldT=$t
    }
    $first=$rows[0];$last=$rows[$rows.Count-1];$peak=($rows | Measure-Object privateMiB -Maximum).Maximum
    Record ("$label observed app PID=$($proc.Id), $($last.elapsed)s/$($rows.Count) samples; private MiB first/last/peak $($first.privateMiB)/$($last.privateMiB)/$peak, threads $($first.threads)/$($last.threads), handles $($first.handles)/$($last.handles), CPU seconds accumulated $($last.cpuSeconds); see CSV. Process only, no real player or GPU claim.")
  } finally {
    if (-not $proc.HasExited) { try { [void]$proc.CloseMainWindow(); [void]$proc.WaitForExit(2000) } catch {} }
    if (-not $proc.HasExited) { $proc.Kill(); [void]$proc.WaitForExit(10000) }
  }
}
function RemoveInstall {
  $un=@(Get-ChildItem -LiteralPath $install -Filter 'unins*.exe' -File)
  Check ($un.Count -eq 1) 'one Inno uninstaller'
  $proc=Start-Process -FilePath $un[0].FullName -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG="'+(Join-Path $logs 'uninstall.log')+'"')) -WindowStyle Hidden -PassThru
  if (-not $proc.WaitForExit(120000)) { throw 'Timed out during uninstall' }
  $until=[DateTime]::UtcNow.AddSeconds(20)
  while((Test-Path -LiteralPath $program) -and [DateTime]::UtcNow -lt $until){Start-Sleep -Milliseconds 300}
  Check (($proc.ExitCode -eq 0) -and (-not(Test-Path -LiteralPath $program))) 'uninstall returned zero and removed installed executable'
}

$cs=Get-CimInstance Win32_ComputerSystem
Record ("Scenario: $Scenario. OS $([Environment]::OSVersion.VersionString), runner image $env:ImageOS/$env:ImageVersion, logical CPUs $([Environment]::ProcessorCount), RAM GiB $([math]::Round($cs.TotalPhysicalMemory/1GB,1)), session $((Get-Process -Id $PID).SessionId).")
$latest=Fetch 'V1.4.2' 'Melos-Setup-V1.4.2.exe' '5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1' 125048417
switch ($Scenario) {
  'fresh' {
    Setup $latest '1.4.2' 'fresh' $true
    $zip=Fetch 'V1.4.2' 'Melos-V1.4.2-win-x64.zip' '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2' 149991708
    $dest=Join-Path $work 'Portable with spaces 便携'
    Expand-Archive -LiteralPath $zip -DestinationPath $dest
    $exes=@(Get-ChildItem -LiteralPath $dest -Filter 'AFMediaBar.exe' -Recurse -File)
    Check ($exes.Count -eq 1) 'portable contains exactly one app'
    AssertVersion $exes[0].FullName '1.4.2'
    Check ((Get-FileHash -LiteralPath $exes[0].FullName).Hash -eq (Get-FileHash -LiteralPath $program).Hash) 'installer and portable app binaries match'
    Check (Test-Path -LiteralPath (Join-Path $exes[0].DirectoryName 'Assets\Focus') -PathType Container) 'portable Focus assets stay adjacent'
    RemoveInstall
    Sample $exes[0].FullName 'portable-post-uninstall' 60 10
  }
  'upgrade' {
    $old=Fetch 'V1.4' 'Melos-Setup-V1.4.exe' 'eafde722792a07e37522f96f4124de43c52e572a3b0d5f2780a4050e4b964868' 125011463
    Setup $old '1.4.0' 'install-old' $true
    # A synthetic user-owned marker checks installer preservation, not schema migration.
    $profile=Join-Path $env:LOCALAPPDATA 'AFMediaBar'
    New-Item -ItemType Directory -Path $profile -Force | Out-Null
    $marker=Join-Path $profile 'packaged-qa-fixture.txt'
    "QA fixture / 保留 / $([guid]::NewGuid())" | Set-Content -LiteralPath $marker -Encoding utf8
    $before=(Get-FileHash -LiteralPath $marker).Hash
    Setup $latest '1.4.2' 'in-place-upgrade' $false
    Check ((Get-FileHash -LiteralPath $marker).Hash -eq $before) 'in-place upgrade preserves synthetic user-data marker byte for byte'
    Sample $program 'upgraded-installed' 90 10
    RemoveInstall
  }
  'idle-45min' {
    Setup $latest '1.4.2' 'soak-fresh' $true
    Sample $program 'installed-idle' 2700 30
  }
}
