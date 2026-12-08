[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('fast-gates','idle-40min')][string]$Lane)
$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue'
$PSNativeCommandUseErrorActionPreference=$false
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or $env:MELOS_QA_TREE -cnotmatch '^[0-9a-f]{40}$') { throw 'Missing disposable runner and source provenance.' }
$work=$env:MELOS_QA_WORK;$logs=$env:MELOS_QA_EVIDENCE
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
  $a=@('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CURRENTUSER','/NOICONS',('/LOG="'+(Join-Path $work ($phase+'-inno.log'))+'"'))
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
  Check ($p.Path -eq $appExe) "$phase process runs from the verified candidate path"
  $duplicate=Start-Process -FilePath $appExe -WorkingDirectory (Split-Path $appExe) -WindowStyle Hidden -PassThru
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
Say "Scenario $Lane, hosted Windows build $([Environment]::OSVersion.Version), image $env:ImageVersion, logical CPUs $([Environment]::ProcessorCount), RAM $([math]::Round($ram,1)) GiB."
Check ($proof.sourceTree -ceq $env:MELOS_QA_TREE -and $proof.runId -ceq $env:GITHUB_RUN_ID -and $proof.runAttempt -ceq $env:GITHUB_RUN_ATTEMPT -and (Hash $candidate) -ceq $proof.setupSHA256) 'candidate installer comes from this exact tested tree and run attempt'
Invoke-WebRequest "https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/$officialName" -OutFile $official -MaximumRetryCount 2
Check ((Get-Item -LiteralPath $official).Length -eq 125048417 -and (Hash $official) -ceq $stableDigest -and $proof.setupSHA256 -cne $stableDigest) 'official V1.4.2 matches pinned size/digest; engineering candidate package is distinct'

if($Lane -eq 'fast-gates'){
  $fresh=Join-Path $work 'Fresh 零安装'
  Check (!(Test-Path -LiteralPath $fresh) -and @(Get-Process -Name $appName -ErrorAction SilentlyContinue).Count -eq 0) 'no previous install folder or running Melos on fresh runner'
  $profile=Fixture 'fresh'
  $at=[datetime]::UtcNow
  WaitSetup (Setup $candidate 'fresh' $fresh) 'fresh install'
  VerifyCandidate $fresh
  $exe=FileFor $fresh;$ap=Launch $exe
  try {
    Start-Sleep -Seconds 13
    ShowSettings $ap $exe 'fresh'
    CheckFixture $profile
  } finally {
    try{Diagnostics 'fresh' $profile $at}finally{EndApp $ap}
  }
  CleanUninstall $fresh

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
  CleanUninstall $upgrade
  Say 'Fast installed gates completed: same-run fresh package and direct Inno upgrade/auto-relaunch. This is not a live update-download test.'
}else{
  $dest=Join-Path $work 'Idle 一致对照'
  $profile=Fixture 'baseline'
  WaitSetup (Setup $official 'stable-quick-idle' $dest) 'official performance reference install'
  GetInstalled $dest
  $exe=FileFor $dest
  $officialExe=Hash $exe
  Check ($officialExe -cne $proof.publishedExeSHA256) 'idle baseline executable differs from candidate'
  $at=[datetime]::UtcNow;$ap=Launch $exe
  try {
    Alive $ap 'V1.4.2 baseline'
    $baseline=Sample $ap 'official' 240 15
  }finally{
    try{Diagnostics 'official' $profile $at}finally{EndApp $ap}
  }
  $profile=Fixture 'soak'
  WaitSetup (Setup $candidate 'idle-upgrade' '') 'candidate installed in the same directory'
  VerifyCandidate $dest
  $at=[datetime]::UtcNow;$ap=Launch $exe
  try {
    Alive $ap 'installed candidate'
    Check ($ap.Path -eq $exe) 'monitored idle process is the actual installed same-run candidate'
    $measured=Sample $ap 'candidate' 2400 30
    Say "Same VM procedure, identical no-player fixture, common 120-240s window: candidate vs official mean private memory $($measured.earlyPrivateMean) vs $($baseline.earlyPrivateMean) MiB, CPU $($measured.earlyCpuPct)% vs $($baseline.earlyCpuPct)% of all logical CPUs. One run per build, not a repeated benchmark."
    Say "Full candidate 40-minute settled means: $($measured.privateMean) MiB private memory and $($measured.cpuWarmPercent)% host CPU."
    ShowSettings $ap $exe 'post-soak'
    CheckFixture $profile
  }finally{
    try{Diagnostics 'candidate' $profile $at}finally{EndApp $ap}
  }
  Say 'Forty-minute installed candidate idle run completed. No physical GPU, playback, power, or display-mode performance claim.'
}
