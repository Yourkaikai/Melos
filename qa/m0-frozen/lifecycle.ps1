[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('fast-gates','idle-40min')][string]$Lane)
$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue'
$PSNativeCommandUseErrorActionPreference=$false
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or $env:MELOS_QA_TREE -cnotmatch '^[0-9a-f]{40}$') { throw 'Missing disposable runner and source provenance.' }
$work=$env:MELOS_QA_WORK;$logs=$env:MELOS_QA_EVIDENCE
. (Join-Path $PSScriptRoot 'read-shortcut-unicode.ps1')
$publish=Join-Path $work 'publish-private'
$proof=Get-Content -LiteralPath (Join-Path $logs 'package-provenance.json') -Raw | ConvertFrom-Json
$candidate=Join-Path (Join-Path $work 'package-private') ([IO.Path]::GetFileName($proof.setupName))
$officialName='Melos-Setup-V1.4.2.exe'
$official=Join-Path $work ('official-'+$officialName)
$stableDigest='5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1'
$demo='{"schemaVersion":2,"settings":{"lyricsEnabled":false,"launchAtStartup":false,"interfaceLanguage":"English","update":{"autoCheckEnabled":false,"lastSeenVersion":"1.4.2"}}}'
$appName='AFMediaBar'
function Say([string]$s){
  Write-Host $s
  $s | Add-Content -LiteralPath (Join-Path $logs 'report.txt') -Encoding utf8
  $s | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
}
function Check([bool]$b,[string]$s){
  if(!$b){ Say "FAIL: $s";throw $s }
  Say "PASS: $s"
}
function Hash([string]$f){return (Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash.ToLowerInvariant()}
function FileFor([string]$inst){return (Join-Path $inst ($appName+'.exe'))}
function Fixture([string]$name){
  $profile=Join-Path $work ('profile-'+$name)
  New-Item -ItemType Directory -Path $profile | Out-Null
  $env:AFMEDIABAR_DATA_DIR=$profile
  [IO.File]::WriteAllText((Join-Path $profile 'settings.json'),$demo,[Text.UTF8Encoding]::new($false))
  return $profile
}
function CheckFixture([string]$profile){
  $data=Get-Content -LiteralPath (Join-Path $profile 'settings.json') -Raw | ConvertFrom-Json
  Check ($data.settings.interfaceLanguage -eq 'English' -and $data.settings.lyricsEnabled -eq $false -and $data.settings.launchAtStartup -eq $false -and $data.settings.update.autoCheckEnabled -eq $false) 'isolated profile retains language, lyrics, startup, and auto-update choices'
}
function Setup([string]$file,[string]$phase,[string]$explicitDir,[int]$waitFor=0,[bool]$relaunch=$false){
  $a=@('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CURRENTUSER',('/LOG="'+(Join-Path $work ($phase+'-inno.log'))+'"'))
  if($explicitDir){$a+=('/DIR="'+$explicitDir+'"')}
  if($waitFor -gt 0){$a+="/WAITFORPID=$waitFor"}
  if($relaunch){$a+='/AUTORELAUNCH=1'}
  return (Start-Process -FilePath $file -ArgumentList $a -WindowStyle Hidden -PassThru)
}
function WaitSetup($p,[string]$phase){
  Check ($p.WaitForExit(190000) -and $p.ExitCode -eq 0) "$phase installer exits zero within timeout"
}
function Launch([string]$exe){
  return (Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -ArgumentList '--startup' -WindowStyle Hidden -PassThru)
}
function Alive($p,[string]$label){
  $p.Refresh()
  if($p.HasExited){throw "$label exited before verification, code $($p.ExitCode)."}
}
function EndApp($p){
  if($p -and !$p.HasExited){
    try{[void]$p.CloseMainWindow();[void]$p.WaitForExit(1500)}catch{}
    if(!$p.HasExited){$p.Kill();[void]$p.WaitForExit(10000)}
  }
}
function GetInstalled([string]$inst){
  $uninstallRoot='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
  $entries=@(Get-ChildItem -LiteralPath $uninstallRoot | ForEach-Object {Get-ItemProperty $_.PSPath} | Where-Object DisplayName -eq 'Melos')
  Check ($entries.Count -eq 1 -and ([string]$entries[0].InstallLocation).TrimEnd('\') -eq $inst) 'one per-user Melos installation at the intended path'
}
function VerifyCandidate([string]$inst){
  $appExe=FileFor $inst
  Check ((Hash $appExe) -ceq $proof.publishedExeSHA256) "installed AFMediaBar.exe byte-for-byte matches exact same-run private publish ($($proof.publishedExeSHA256))"
  GetInstalled $inst
  $expects=@(Get-ChildItem -LiteralPath $publish -Recurse -File)
  $wrong=@(foreach($f in $expects){
    $relative=[IO.Path]::GetRelativePath($publish,$f.FullName)
    $target=Join-Path $inst $relative
    if(!(Test-Path -LiteralPath $target -PathType Leaf) -or (Hash $target) -cne (Hash $f.FullName)){$relative}
  })
  Check ($expects.Count -gt 10 -and $wrong.Count -eq 0) "all $($expects.Count) file payloads, native DLLs and Focus assets match the private publish"
}
$script:shortcutGaps=[Collections.Generic.List[string]]::new()
function ProgramRoots{
  return @(
    [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
    [Environment]::GetFolderPath([Environment+SpecialFolder]::CommonPrograms)
    (Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs')
    (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs')
  )|Where-Object {$_ -and (Test-Path -LiteralPath $_ -PathType Container)}|Sort-Object -Unique
}
function Normalize-ExistingPath([string]$p){
  if(!$p){return ''}
  $p=[Environment]::ExpandEnvironmentVariables($p).Trim('"')
  if($p.StartsWith('\\?\')){$p=$p.Substring(4)}
  try{return (Get-Item -LiteralPath ([IO.Path]::GetFullPath($p)) -ErrorAction Stop).FullName}catch{return $p}
}
function RealShortcut([string]$exe,[string]$phase){
  $roots=@(ProgramRoots)
  $fromLog=@(foreach($file in (Get-ChildItem $work -Filter '*-inno.log' -File)){
      foreach($hit in (Select-String -LiteralPath $file.FullName -Pattern '([A-Za-z]:\\[^"\r\n]*\\Melos\.lnk)\s*$')){
        [pscustomobject]@{setupLog=$file.Name;link=$hit.Matches[0].Groups[1].Value.Trim().TrimEnd('"')}
      }
  })
  $grouped=@(foreach($root in $roots){Get-ChildItem -LiteralPath $root -Recurse -Filter 'Melos.lnk' -File -ErrorAction SilentlyContinue | ForEach-Object FullName})
  $paths=@(@($grouped)+@($fromLog|ForEach-Object link)| Where-Object {$_ -and (Test-Path -LiteralPath $_ -PathType Leaf)}|Sort-Object -Unique)
  $probe=@(foreach($file in $paths){
    try{
      $item=[MelosUnicodeShortcut]::Read($file)
      [pscustomobject]@{leaf=[IO.Path]::GetFileName($file);folder=[IO.Path]::GetFileName((Split-Path $file -Parent));
        fullLink=$file;target=(Normalize-ExistingPath $item.Target);args=[string]$item.Arguments;
        inspector='native IShellLinkW read-only';readError=$null}
    }catch{[pscustomobject]@{fullLink=$file;target='';args='';inspector='native IShellLinkW read-only';readError=$_.Exception.GetType().Name}}
  })
  $expected=Normalize-ExistingPath $exe
  $matches=@($probe|Where-Object { [string]::Equals($_.target,$expected,[StringComparison]::OrdinalIgnoreCase) -and [string]::IsNullOrWhiteSpace($_.args) })
  Say ('Shortcut check ['+$phase+']: personal/common path count='+$roots.Count+'; links confirmed by installer log='+$fromLog.Count+'; .lnk read='+$paths.Count+'; matching target='+$matches.Count)
  [ordered]@{phase=$phase;programsLocations=$roots;installerIconRows=$fromLog;observedLinks=$probe;expected=$expected;correct=$matches.Count}|
    ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $logs ('shortcut-'+$phase+'.json')) -Encoding utf8
  if($matches.Count -ne 1){
    $script:shortcutGaps.Add($phase)
    Say ('NOT PASSED: original .lnk for '+$phase+'; only direct executable will be used for independently reported remainder, no shortcut created by QA.')
    return $null
  }
  Say ('PASS: actual setup-created .lnk targets verified exact executable for '+$phase)
  return $matches[0].fullLink
}
function Remove-OwnedInstall([string]$inst){
  $exe=FileFor $inst
  $before=@(foreach($d in (ProgramRoots)){Get-ChildItem -LiteralPath $d -Recurse -Filter 'Melos.lnk' -File -ErrorAction SilentlyContinue})
  $normalizedExe=Normalize-ExistingPath $exe
  $known=@(foreach($existing in $before){
    try{
      $prior=[MelosUnicodeShortcut]::Read($existing.FullName)
      if([string]::Equals((Normalize-ExistingPath $prior.Target),$normalizedExe,[StringComparison]::OrdinalIgnoreCase)){$existing.FullName}
    }catch{}
  })
  CleanUninstall $inst
  $uninstallRoot='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
  $entries=@(Get-ChildItem -LiteralPath $uninstallRoot -ErrorAction SilentlyContinue | ForEach-Object {Get-ItemProperty $_.PSPath} | Where-Object DisplayName -eq 'Melos')
  $left=@($known|Where-Object {Test-Path -LiteralPath $_ -PathType Leaf})
  Check ($left.Count -eq 0 -and $entries.Count -eq 0) 'uninstaller removed registration and any installer shortcut witnessed for this install'
}
function WaitOriginalRelaunch([string]$appExe,[int]$oldPid){
  $until=[DateTime]::UtcNow.AddSeconds(30)
  do {
    $matching=@(Get-Process -Name $appName -ErrorAction SilentlyContinue | Where-Object { $_.Id -ne $oldPid -and $_.Path -eq $appExe })
    if($matching.Count -gt 1){throw 'Relaunch created duplicate Melos processes.'}
    if($matching.Count -eq 1){return $matching[0]}
    Start-Sleep -Milliseconds 350
  }while([DateTime]::UtcNow -lt $until)
  throw 'Installer did not automatically relaunch the candidate at the expected path.'
}
function ShowSettings($p,[string]$appExe,[string]$phase){
  Alive $p $phase
  Check ($p.Path -eq $appExe) "$phase process runs from the verified expected installation path"
  $link=RealShortcut $appExe ('relaunch-'+$phase)
  if(!$link){$link=$appExe}
  $duplicate=Start-Process -FilePath $link -WorkingDirectory (Split-Path $appExe) -PassThru
  Check ($duplicate.WaitForExit(20000) -and $duplicate.ExitCode -eq 0 -and !$p.HasExited) "$phase ordinary second launch exits and activates the existing instance"
  & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'uia-settings.ps1') -AppPid $p.Id -Phase $phase -Evidence $logs
  Check ($LASTEXITCODE -eq 0) "$phase Settings opening and search text entry confirmed via Windows UI Automation"
}
function CleanUninstall([string]$inst){
  $un=@(Get-ChildItem -LiteralPath $inst -Filter 'unins*.exe' -File)
  Check ($un.Count -eq 1) 'standard per-user uninstaller is present'
  $p=Start-Process -FilePath $un[0].FullName -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART') -WindowStyle Hidden -PassThru
  Check ($p.WaitForExit(110000) -and $p.ExitCode -eq 0 -and !(Test-Path -LiteralPath (FileFor $inst))) 'controlled uninstall removed candidate executable'
}
function Diagnostics([string]$label,[string]$profile,[datetime]$since,[bool]$expectedAppLog=$true){
  $appLog=Join-Path $profile 'logs\app.log'
  $crashLog=Join-Path $profile 'logs\crash.log'
  $recent=$false;$warn=0;$errors=0;$crash=0;$watchdog=0
  $counts=[ordered]@{};$exceptions=@();$eventCodes=@()
  if(Test-Path -LiteralPath $appLog -PathType Leaf){
    $recent=(Get-Item -LiteralPath $appLog).LastWriteTimeUtc -ge $since.AddSeconds(-1)
    $rows=@(Get-Content -LiteralPath $appLog -ErrorAction SilentlyContinue)
    foreach($row in $rows){
      if($row -match '\[(?<lev>WRN|ERR)\]\s+\[(?<cat>[A-Za-z0-9_.-]{1,48})\]'){
        $lev=$Matches['lev'];$cat=$Matches['cat']
        if($lev -eq 'WRN'){$warn++}else{$errors++}
        if($cat -eq 'Crash'){$crash++}
        if($cat -match 'Watchdog|UiFreeze'){$watchdog++}
        $key="$lev/$cat";if(!$counts.Contains($key)){$counts[$key]=0};$counts[$key]++
      }
    }
  }
  $crashBytes=0
  if(Test-Path -LiteralPath $crashLog -PathType Leaf){
    $crashBytes=(Get-Item -LiteralPath $crashLog).Length
    $exceptions=@(Get-Content -LiteralPath $crashLog | ForEach-Object {
       if($_ -match '^ExceptionType:\s+(?<kind>[A-Za-z][A-Za-z0-9_.+]{1,143})\s*$'){$Matches['kind']}
    } | Select-Object -Unique)
  }
  $eventsReadable=$true
  try{
    $events=@(Get-WinEvent -FilterHashtable @{LogName='Application'; StartTime=$since.ToLocalTime(); Id=@(1000,1001,1026)} -ErrorAction Stop)
    $eventCodes=@($events | Where-Object { $_.ProviderName -in @('Application Error','Windows Error Reporting','.NET Runtime') -and $_.Message -match '\bAFMediaBar\.exe\b' } | ForEach-Object { [pscustomobject]@{id=$_.Id;utc=$_.TimeCreated.ToUniversalTime().ToString('o')} })
  }catch{
    if($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*'){$eventsReadable=$false}
  }
  [ordered]@{label=$label;appLogFresh=$recent;warningLinesInLog=$warn;errorLinesInLog=$errors;categories=$counts;watchdogLinesInLog=$watchdog;
    crashLogBytes=$crashBytes;reportedExceptionTypes=$exceptions;eventLogReadable=$eventsReadable;applicationFaultEvents=$eventCodes} |
    ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $logs ('diagnostics-'+$label+'.json')) -Encoding utf8
  Say "Diagnostics $label : log current=$recent, retained warnings=$warn errors=$errors watchdog=$watchdog, crash-log bytes=$crashBytes; Windows event log accessible=$eventsReadable matched events=$($eventCodes.Count). Raw content not uploaded."
  if($expectedAppLog){Check $recent "$label same isolated profile produced a current startup log"}
  Check ($crashBytes -eq 0 -and $crash -eq 0 -and $eventCodes.Count -eq 0) "$label no process crash detected in app and available Windows logs"
}
function Sample($p,[string]$label,[int]$duration,[int]$interval){
  $time=[Diagnostics.Stopwatch]::StartNew()
  $rows=[System.Collections.Generic.List[object]]::new()
  $lastT=0.0;$lastCPU=0.0
  $file=Join-Path $logs ('idle-'+$label+'.csv')
  do{
    Start-Sleep -Seconds $interval
    Alive $p $label
    $t=$time.Elapsed.TotalSeconds;$cpu=$p.TotalProcessorTime.TotalSeconds
    $pct=[math]::Round(100*($cpu-$lastCPU)/(($t-$lastT)*[Environment]::ProcessorCount),3)
    $r=[pscustomobject]@{elapsedSec=[math]::Round($t,1);privateMiB=[math]::Round($p.PrivateMemorySize64/1MB,2);
      workingSetMiB=[math]::Round($p.WorkingSet64/1MB,2);threads=$p.Threads.Count;handles=$p.HandleCount;hostCpuPct=$pct;cpuSeconds=[math]::Round($cpu,3)}
    $rows.Add($r)
    $r | Export-Csv -LiteralPath $file -Append -NoTypeInformation
    if($rows.Count -eq 1 -or $rows.Count % 10 -eq 0){Write-Host "$label sample: $($r | ConvertTo-Json -Compress)"}
    $lastT=$t;$lastCPU=$cpu
  }while($time.Elapsed.TotalSeconds -lt $duration)
  $settled=@($rows | Where-Object elapsedSec -ge 120)
  $start=$settled[0];$end=$settled[-1]
  $mem=$settled|Measure-Object privateMiB -Average -Maximum
  $cpuAvg=100*($end.cpuSeconds-$start.cpuSeconds)/(($end.elapsedSec-$start.elapsedSec)*[Environment]::ProcessorCount)
  # Also compare a common early 120-240s window for parity with the four-minute official run.
  $early=@($settled | Where-Object elapsedSec -le 245)
  $earlyMean=($early | Measure-Object privateMiB -Average).Average
  $firstEarly=$early[0];$lastEarly=$early[-1]
  $earlyCPU=100*($lastEarly.cpuSeconds-$firstEarly.cpuSeconds)/(($lastEarly.elapsedSec-$firstEarly.elapsedSec)*[Environment]::ProcessorCount)
  $sr=[pscustomobject]@{earlyPrivateMean=[math]::Round($earlyMean,2);earlyCpuPct=[math]::Round($earlyCPU,3); samples=$rows.Count;seconds=$end.elapsedSec;privateMean=[math]::Round($mem.Average,2);privatePeak=$mem.Maximum;
    firstPrivate=$start.privateMiB;lastPrivate=$end.privateMiB;firstThreads=$start.threads;lastThreads=$end.threads;
    firstHandles=$start.handles;lastHandles=$end.handles;cpuWarmPercent=[math]::Round($cpuAvg,3) }
  Say "Idle stats $label, process only, after 120 sec warmup: $($sr | ConvertTo-Json -Compress)"
  if($label -eq 'candidate'){
    if(($end.privateMiB-$start.privateMiB -ge 128 -and $end.privateMiB -ge 2*$start.privateMiB) -or $end.threads-$start.threads -ge 150 -or $end.handles-$start.handles -ge 2000){
      throw 'Strong idle-runaway signal; inspect the saved sample CSV.'
    }
  }
  return $sr
}

$stableStarted=[datetime]::UtcNow
$ram=(Get-CimInstance -ClassName Win32_ComputerSystem).TotalPhysicalMemory/1GB
$os=Get-CimInstance Win32_OperatingSystem
Say "Scenario $Lane, Windows $($os.Caption) $([Environment]::OSVersion.Version), ProductType=$($os.ProductType) architecture=$($os.OSArchitecture); hosted image $env:ImageVersion, logical CPUs $([Environment]::ProcessorCount), RAM $([math]::Round($ram,1)) GiB."
Check ($proof.sourceTree -ceq $env:MELOS_QA_TREE -and $proof.runId -ceq $env:GITHUB_RUN_ID -and $proof.runAttempt -ceq $env:GITHUB_RUN_ATTEMPT -and (Hash $candidate) -ceq $proof.setupSHA256) 'candidate installer comes from this exact tested tree and run attempt'
Invoke-WebRequest "https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/$officialName" -OutFile $official -MaximumRetryCount 2
Check ((Get-Item -LiteralPath $official).Length -eq 125048417 -and (Hash $official) -ceq $stableDigest -and $proof.setupSHA256 -cne $stableDigest) 'official V1.4.2 matches pinned size/digest; engineering candidate package is distinct'

if($Lane -ne 'fast-gates'){throw 'Lifecycle entry must not bypass the same-run runtime handoff.'}
$ownedFirewall=@()
try {
foreach($dir in ('Fresh 零安装','Existing 升级')){
  $rule='Melos-owned-m0-no-feed-'+[Guid]::NewGuid().ToString('N')
  New-NetFirewallRule -DisplayName $rule -Direction Outbound -Action Block -Profile Any -Program (Join-Path (Join-Path $work $dir) 'AFMediaBar.exe') | Out-Null
  $ownedFirewall+=$rule
}
Say 'Exact tested app paths cannot contact live update/media endpoints from this runner.'
if($Lane -eq 'fast-gates'){
  $fresh=Join-Path $work 'Fresh 零安装'
  Check (!(Test-Path -LiteralPath $fresh) -and @(Get-Process -Name $appName -ErrorAction SilentlyContinue).Count -eq 0) 'no previous install folder or running Melos on fresh runner'
  $profile=Join-Path $work 'fresh-empty-profile'
  New-Item -Path $profile -ItemType Directory | Out-Null
  $env:AFMEDIABAR_DATA_DIR=$profile
  Check (!(Test-Path (Join-Path $profile 'settings.json'))) 'fresh test profile starts without settings or history'
  $at=[datetime]::UtcNow
  WaitSetup (Setup $candidate 'fresh' $fresh) 'fresh install'
  VerifyCandidate $fresh
  $exe=FileFor $fresh
  $link=RealShortcut $exe 'fresh-first'
  if(!$link){$link=$exe}
  $first=Start-Process -FilePath $link -WorkingDirectory $fresh -PassThru
  $ap=WaitOriginalRelaunch $exe -1
  try {
    Start-Sleep -Seconds 13
    ShowSettings $ap $exe 'fresh'
    Check (Test-Path (Join-Path $profile 'settings.json')) 'first run created a fresh settings file from scratch'
  } finally {
    try{Diagnostics 'fresh' $profile $at}finally{EndApp $ap}
  }
  Remove-OwnedInstall $fresh

  $upgrade=Join-Path $work 'Existing 升级'
  $profile=Fixture 'upgrade'
  WaitSetup (Setup $official 'old' $upgrade) 'official baseline install'
  GetInstalled $upgrade
  $exe=FileFor $upgrade
  $v=(Get-Item -LiteralPath $exe).VersionInfo
  $original=(Hash $exe)
  Check ($v.FileMajorPart -eq 1 -and $v.FileMinorPart -eq 4 -and $v.FileBuildPart -eq 2 -and $original -cne $proof.publishedExeSHA256) 'official starting program is V1.4.2, distinct from the candidate program'
  $old=Launch $exe
  try{
    Start-Sleep -Seconds 12
    Alive $old 'official process'
    $oldId=$old.Id
    CheckFixture $profile
    $at=[datetime]::UtcNow
    $installer=Setup $candidate 'hand-off' '' $oldId $true
    Start-Sleep -Seconds 4
    Alive $old 'official process during handoff'
    Check (!$installer.HasExited -and (Hash $exe) -ceq $original) 'candidate installer waits while the official process is still alive'
    EndApp $old
    WaitSetup $installer 'in-place update installer handoff (controlled process exit)'
    VerifyCandidate $upgrade
    $ap=WaitOriginalRelaunch $exe $oldId
    try {
      Start-Sleep -Seconds 8
      ShowSettings $ap $exe 'upgraded'
      CheckFixture $profile
    }finally{
      try{Diagnostics 'upgraded' $profile $at}finally{EndApp $ap}
    }
  }finally{EndApp $old}
  Remove-OwnedInstall $upgrade
  CheckFixture $profile
  $restoreAt=[datetime]::UtcNow
  WaitSetup (Setup $official 'recovery-v142' $upgrade) 'recovery (clean reinstall of official prior release)'
  GetInstalled $upgrade
  Check ((Hash $exe) -ceq $original) 'rollback uses exactly the prior official executable bytes, not candidate'
  $restoreLink=RealShortcut $exe 'recovery-first'
  if(!$restoreLink){$restoreLink=$exe}
  $restoreLaunch=Start-Process -FilePath $restoreLink -WorkingDirectory $upgrade -PassThru
  $restored=WaitOriginalRelaunch $exe -1
  try {
    Start-Sleep -Seconds 12
    ShowSettings $restored $exe 'recovered-official-v142'
    CheckFixture $profile
  }finally{try{Diagnostics 'recovered-official' $profile $restoreAt}finally{EndApp $restored}}
  Remove-OwnedInstall $upgrade
  Check ([string]::Equals((Hash $candidate),$proof.setupSHA256,[StringComparison]::Ordinal)) 'same freeze checksum remains fixed after all installs and uninstall/recovery'
  [ordered]@{shortcutGaps=$script:shortcutGaps.ToArray();fullRestRecovery=$true;setupHash=$proof.setupSHA256;scope='actual single-package Server x64 lifecycle; no production feed'} |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $logs 'installer-lifecycle-final.json') -Encoding utf8
  if($script:shortcutGaps.Count -eq 0) { Say 'Package lifecycle through real Start Menu shortcuts and recovery completed.' }
  else { Say ('Package lifecycle completed with shortcut failures: '+($script:shortcutGaps -join ', ')); throw 'Installer shortcut gate not accepted; see independent other observed cases.' }

}
}finally{
 foreach($rule in $ownedFirewall){Remove-NetFirewallRule -DisplayName $rule -ErrorAction SilentlyContinue}
}
