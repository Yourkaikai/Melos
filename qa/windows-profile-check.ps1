# Only for ephemeral GitHub-hosted Windows runners. No external accounts or data.
param([Parameter(Mandatory)][ValidateSet('profile-roundtrip','activation-ui','version-baseline')][string]$Scenario)
$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') { throw 'Disposable GitHub-hosted Windows only' }
$work=Join-Path $env:RUNNER_TEMP ('profile-qa-'+[guid]::NewGuid().ToString('N'))
$logs=Join-Path $env:RUNNER_TEMP 'melos-profile-evidence'
$install=Join-Path $work 'Melos Installed'
$exe=Join-Path $install 'AFMediaBar.exe'
New-Item -ItemType Directory -Path $work,$logs | Out-Null
$ests=@{
  '1.4.0'=@('V1.4','eafde722792a07e37522f96f4124de43c52e572a3b0d5f2780a4050e4b964868');
  '1.4.2'=@('V1.4.2','5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1')
}
$demo='{"schemaVersion":2,"settings":{"lyricsEnabled":false,"launchAtStartup":false,"interfaceLanguage":"English"}}'
function Say([string]$s){Write-Host $s;$s | Add-Content -LiteralPath (Join-Path $logs 'report.txt') -Encoding utf8;$s | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8}
function AssertIt([bool]$b,[string]$s){if(!$b){Say "FAIL: $s";throw $s};Say "PASS: $s"}
function Put([string]$path,[string]$value){[IO.File]::WriteAllText($path,$value,[Text.UTF8Encoding]::new($false))}
function Install([string]$ver){
  $release=$ests[$ver][0];$name="Melos-Setup-$release.exe";$pkg=Join-Path $work $name
  Invoke-WebRequest "https://github.com/Yourkaikai/Melos/releases/download/$release/$name" -OutFile $pkg -MaximumRetryCount 2
  AssertIt ((Get-FileHash -LiteralPath $pkg).Hash -eq $ests[$ver][1]) "$ver installer matches pinned digest"
  $p=Start-Process -FilePath $pkg -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS','/CURRENTUSER',('/DIR="'+$install+'"')) -PassThru -WindowStyle Hidden
  AssertIt ($p.WaitForExit(160000) -and $p.ExitCode -eq 0) "$ver installer exits zero"
  $v=(Get-Item -LiteralPath $exe).VersionInfo
  AssertIt ("$($v.FileMajorPart).$($v.FileMinorPart).$($v.FileBuildPart)" -eq $ver) "installed PE version $ver"
}
function Profile([string]$name) {
  $env:AFMEDIABAR_DATA_DIR=Join-Path $work $name
  New-Item -Path $env:AFMEDIABAR_DATA_DIR -ItemType Directory | Out-Null
  return (Join-Path $env:AFMEDIABAR_DATA_DIR 'settings.json')
}
function StartApp {
  return (Start-Process -FilePath $exe -WorkingDirectory $install -ArgumentList '--startup' -WindowStyle Hidden -PassThru)
}
function EndApp($p) {
  if ($p -and -not $p.HasExited){ try{[void]$p.CloseMainWindow();[void]$p.WaitForExit(1000)}catch{};if(-not $p.HasExited){$p.Kill();[void]$p.WaitForExit(10000)} }
}
function MeasureVersion([string]$version) {
  Install $version
  $cfg=Profile ("clean-"+$version);Put $cfg $demo
  $p=StartApp; $sw=[Diagnostics.Stopwatch]::StartNew();$rows=@();$file=Join-Path $logs ("idle-"+$version+".csv")
  try{
    foreach($i in 1..9) {
      Start-Sleep -Seconds 10;$p.Refresh()
      if($p.HasExited){throw "$version app exited during sample $i"}
      $r=[pscustomobject]@{time=[math]::Round($sw.Elapsed.TotalSeconds,2);privateMiB=[math]::Round($p.PrivateMemorySize64/1MB,2);wsMiB=[math]::Round($p.WorkingSet64/1MB,2);threads=$p.Threads.Count;handles=$p.HandleCount;cpuSeconds=$p.TotalProcessorTime.TotalSeconds}
      $r | Export-Csv -LiteralPath $file -Append -NoTypeInformation;$rows+= $r
    }
    # Exclude first 30 s from rolling CPU and private-memory ranges. This is one VM, not a fleet benchmark.
    $warm=@($rows | Select-Object -Skip 2);$s=$warm[0];$e=$warm[-1];$pct=100*($e.cpuSeconds-$s.cpuSeconds)/(($e.time-$s.time)*[Environment]::ProcessorCount)
    $m=$warm | Measure-Object -Property privateMiB -Average -Maximum
    Say ("RESULT version={0} 90s wall, warm30-90: privateMiB mean={1:N2} peak={2:N2} last={3} threads={4}->{5} handles={6}->{7} hostCpuPct={8:N3}; idle, no media." -f $version,$m.Average,$m.Maximum,$e.privateMiB,$s.threads,$e.threads,$s.handles,$e.handles,$pct)
  }finally{EndApp $p}
}

Say ("$Scenario on Windows {0} {1}, {2} logical CPUs." -f [Environment]::OSVersion.Version,$env:ImageVersion,[Environment]::ProcessorCount)
switch ($Scenario) {
 'version-baseline' {
   MeasureVersion '1.4.0';MeasureVersion '1.4.2'
 }
 'profile-roundtrip' {
   Install '1.4.0'
   $cfg=Profile '真实设置 round trip';Put $cfg $demo;$p=StartApp
   try {Start-Sleep -Seconds 13;$p.Refresh();AssertIt (!$p.HasExited) 'V1.4 opens the existing synthetic schema-2 settings'}finally{EndApp $p}
   $prior=Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json
   AssertIt ($prior.settings.lyricsEnabled -eq $false -and $prior.settings.interfaceLanguage -eq 'English') 'old executable leaves chosen lyric/language settings available'
   Install '1.4.2'
   $p=StartApp
   try {Start-Sleep -Seconds 12;$p.Refresh();AssertIt (!$p.HasExited) 'V1.4.2 starts with the previous version profile'}finally{EndApp $p}
   $after=Get-Content -LiteralPath $cfg -Raw | ConvertFrom-Json
   AssertIt ($after.settings.lyricsEnabled -eq $false -and $after.settings.interfaceLanguage -eq 'English') 'actual user-facing settings survive the upgrade and first new-version start'
   $broken=Profile 'backup recovery';Put $broken '{unfinished';Put ($broken+'.bak') $demo;$p=StartApp
   try{
     Start-Sleep -Seconds 10;$p.Refresh()
     $restored=Get-Content -LiteralPath $broken -Raw|ConvertFrom-Json
     $q=@(Get-ChildItem -LiteralPath $env:AFMEDIABAR_DATA_DIR -Filter 'settings.json.invalid-*' -File)
     AssertIt (!$p.HasExited -and $q.Count -eq 1 -and [IO.File]::ReadAllText($q[0].FullName) -eq '{unfinished') 'corrupt original is preserved while app continues'
     AssertIt ($restored.schemaVersion -eq 2 -and $restored.settings.lyricsEnabled -eq $false -and $restored.settings.interfaceLanguage -eq 'English') 'actual released app restores the backup settings rather than defaults'
   }finally{EndApp $p}
   $legacy=Profile 'older schema';$old='{"schemaVersion":14,"settings":{"lyricsEnabled":false,"launchAtStartup":false,"interfaceLanguage":"TraditionalChinese"}}';Put $legacy $old;$p=StartApp
   try{Start-Sleep -Seconds 10;$p.Refresh();$restored=Get-Content -LiteralPath $legacy -Raw|ConvertFrom-Json
     $q=@(Get-ChildItem -LiteralPath $env:AFMEDIABAR_DATA_DIR -Filter 'settings.json.unsupported-*' -File)
     AssertIt (!$p.HasExited -and $q.Count -eq 1 -and [IO.File]::ReadAllText($q[0].FullName) -eq $old) 'schema-14 settings file is archived intact, not deleted'
     AssertIt ($restored.schemaVersion -eq 2 -and $restored.settings.lyricsEnabled -eq $true) 'legacy user choices reset to current defaults; this is not preference migration'
   }finally{EndApp $p}
 }
 'activation-ui' {
   Install '1.4.2';$cfg=Profile 'UI activation';Put $cfg $demo
   $p=StartApp
   try {
     Start-Sleep -Seconds 14;$p.Refresh();AssertIt (!$p.HasExited) 'main app ready for a second normal launch'
     $second=Start-Process -FilePath $exe -WorkingDirectory $install -PassThru -WindowStyle Hidden
     AssertIt ($second.WaitForExit(18000) -and $second.ExitCode -eq 0 -and !$p.HasExited) 'second process exits zero and retains original instance'
     & "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'windows-settings-ui.ps1') -AppPid $p.Id -Evidence $logs
     AssertIt ($LASTEXITCODE -eq 0) 'Settings search field verified through Windows UI Automation in the original PID'
   }finally{EndApp $p}
 }
}
