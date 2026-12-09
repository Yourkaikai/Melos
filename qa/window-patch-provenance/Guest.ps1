param([Parameter(Mandatory=$true)][string]$FixtureDrive)
$ErrorActionPreference='Stop'
$rt=Join-Path $env:LOCALAPPDATA 'OwnMelosReleaseStartupLab'
New-Item -ItemType Directory -Force -Path $rt | Out-Null
if (Test-Path (Join-Path $rt 'supervisor.started')) {exit 0}
$rows=New-Object 'System.Collections.Generic.List[object]'
$start=Get-Date
$serial=$null
$fat=$null
try {
  $serial=[IO.Ports.SerialPort]::new('COM1',115200,[IO.Ports.Parity]::None,8,[IO.Ports.StopBits]::One)
  $serial.WriteTimeout=1200
  $serial.Open()
} catch { $serial=$null }
try {
  $outDisk=Get-CimInstance Win32_LogicalDisk -Filter "VolumeName='QAOUT'" | Select-Object -First 1
  if ($outDisk) {$fat=Join-Path ($outDisk.DeviceID+'\') 'WIN10.ndjson'}
} catch {}
function Report([string]$key,$value) {
  $item=[ordered]@{key=$key;observation=$value}
  $rows.Add($item)
  $line='MELOS_WIN10_QA '+($item | ConvertTo-Json -Depth 10 -Compress)
  if ($serial -and $serial.IsOpen) {
    try {$serial.WriteLine($line)} catch {}
  }
  $line | Add-Content -LiteralPath (Join-Path $rt 'observations.ndjson') -Encoding UTF8
  if ($fat) { try {$line|Add-Content -LiteralPath $fat -Encoding UTF8} catch {} }
}
function Get-Owned([string]$file) {
  @(Get-Process AFMediaBar -ErrorAction SilentlyContinue | Where-Object {
      $_.Path -eq $file -and $_.SessionId -eq (Get-Process -Id $PID).SessionId
  })
}
function WinCode($p) {
  if ($p -and $p.HasExited) {
    $signed=[int]$p.ExitCode
    $u=[BitConverter]::ToUInt32([BitConverter]::GetBytes($signed),0)
    return ('0x{0:X8}' -f $u)
  }
  return $null
}
function StandardPrereqs {
  $keys=@(
    'HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64',
    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x64',
    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}',
    'HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
  )
  $state=@()
  foreach ($k in $keys) {
    $a=Get-ItemProperty -LiteralPath $k -ErrorAction SilentlyContinue
    $state+= [ordered]@{exists=($null -ne $a);major=$a.Major;minor=$a.Minor;installed=$a.Installed;webVersion=$a.pv}
  }
  return [ordered]@{
    vc64=$state[0];vc32=$state[1];wv2Machine=$state[2];wv2User=$state[3];
    dlls=@('vcruntime140.dll','vcruntime140_1.dll','msvcp140.dll','ucrtbase.dll' | ForEach-Object {
        $path=Join-Path $env:windir ('System32\'+$_)
        [ordered]@{name=$_;present=(Test-Path -LiteralPath $path);version=if(Test-Path -LiteralPath $path){(Get-Item -LiteralPath $path).VersionInfo.FileVersion}else{$null}}})
  }
}
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class OwnWin10Native {
    public sealed class Record {
        public string Title {get;set;}
        public string Kind {get;set;}
        public bool Responds {get;set;}
    }
    private delegate bool Callback(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Callback fn, IntPtr unused);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd,StringBuilder value,int cap);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd,StringBuilder value,int cap);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp,uint flags,uint wait,out UIntPtr result);
    public static Record[] Visible(uint pid) {
        var report=new List<Record>();
        EnumWindows(delegate(IntPtr h, IntPtr _) {
           uint who;
           GetWindowThreadProcessId(h,out who);
           if (who!=pid || !IsWindowVisible(h)) return true;
           var title=new StringBuilder(220);
           var cls=new StringBuilder(220);
           GetWindowText(h,title,title.Capacity);
           GetClassName(h,cls,cls.Capacity);
           UIntPtr ok;
           report.Add(new Record{Title=title.ToString(),Kind=cls.ToString(),Responds=SendMessageTimeout(h,0,IntPtr.Zero,IntPtr.Zero,2,150,out ok)!=IntPtr.Zero});
           return true;
        },IntPtr.Zero);
        return report.ToArray();
    }
}
'@
function Run-Startup([string]$case,[string]$file,[string]$entry,[string]$data,[switch]$ObserveSingleClickOnly) {
  $env:AFMEDIABAR_DATA_DIR=$data
  $preExisting=Test-Path -LiteralPath (Join-Path $data 'logs\app.log')
  $stopwatch=[Diagnostics.Stopwatch]::StartNew()
  $nativeLaunch=$null
  $launchException=$null
  try {
    # The command has no --startup flag. A genuine .lnk must go through ShellExecute.
    $nativeLaunch=Start-Process -FilePath $entry -WorkingDirectory (Split-Path $file -Parent) -PassThru
  } catch {$launchException=$_.Exception.Message }
  $one=$null
  while($stopwatch.Elapsed.TotalSeconds -lt 9 -and !$one) {
    $obs=@(Get-Owned $file)
    if($obs.Count -eq 1) {$one=$obs[0]}
    elseif ($nativeLaunch -and $nativeLaunch.HasExited) {break}
    else {Start-Sleep -Milliseconds 100}
  }
  if ($one) {Start-Sleep -Milliseconds 6200}
  $actual=@(Get-Owned $file)
  $still=($one -and $actual.Count -eq 1 -and $actual[0].Id -eq $one.Id)
  $primeWindows=@()
  $repeatExit=$null
  $settings=$null
  if($still){
    $primeWindows=@([OwnWin10Native]::Visible($one.Id))
    if (!$ObserveSingleClickOnly) {
      $second=Start-Process -FilePath $file -WorkingDirectory (Split-Path $file -Parent) -PassThru
      if($second.WaitForExit(7500)) {$repeatExit=WinCode $second}
      for($n=0;$n -lt 34;$n++){
        $wins=@([OwnWin10Native]::Visible($one.Id))
        if(@($wins|Where-Object {$_.Responds -and $_.Title -match 'settings|设置|設定'}).Count -gt 0) {$settings=$true;break}
        else {$settings=$false; Start-Sleep -Milliseconds 180}
      }
    }
  }
  $appLog=Test-Path -LiteralPath (Join-Path $data 'logs\app.log')
  $cr=Join-Path $data 'logs\crash.log'
  $crashLog=Test-Path -LiteralPath $cr
  $crashSources=@()
  if($crashLog){
    $crashSources=@(Select-String -LiteralPath $cr -Pattern '^Source:|^Entry:|^ExceptionType:|^OSDescription:|^AppVersion:' |
       ForEach-Object {$_.Line.Trim()} | Select-Object -First 12)
  }
  $applicationEvents=@(Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$start;Id=1000,1001,1023,1026,33,59} -ErrorAction SilentlyContinue |
      Where-Object { $_.Message -match 'AFMediaBar\.exe'} | ForEach-Object { @{id=$_.Id;provider=$_.ProviderName;executionEngineFatal=($_.Message -match '(?i)80131506')} } | Select-Object -First 12)
  $disposition=if($still){'stays-same-PID'}elseif($one -or $nativeLaunch){'issued-but-did-not-stay'}else{'no-process-observed'}
  Report 'startup' ([ordered]@{
    test=$case; entry=if($entry -eq $file){'direct exact exe'}else{'actual installed Start Menu .lnk'};
    disposition=$disposition; immediateWin32Error=$launchException; firstExit=WinCode $nativeLaunch;
    initiallyHadAppLog=$preExisting; appLog=$appLog; crashLog=$crashLog; crashSources=$crashSources;
    windowsFromFirstClick=$primeWindows; repeatProcessExit=$repeatExit; originalResponsiveSettingsAfterRepeat=$settings;
    ownImageInstances=@(Get-Owned $file).Count; events=$applicationEvents;
    payloadSHA256=(Get-FileHash -LiteralPath $file).Hash;
    applocalCoreclrAtRoot=(Test-Path -LiteralPath (Join-Path (Split-Path $file) 'coreclr.dll'));
    windowsKernelVersion=(Get-Item -LiteralPath (Join-Path $env:windir 'System32\KernelBase.dll')).VersionInfo.FileVersion;
    clrOwnedModules=if($still){@($one.Modules | Where-Object {$_.ModuleName -match '^(AFMediaBar\.exe|coreclr\.dll|clrjit\.dll|clrgc\.dll)
    sampleSeconds=[Math]::Round($stopwatch.Elapsed.TotalSeconds,1)
  })
  foreach($p in @(Get-Owned $file)){Stop-Process -Id $p.Id -ErrorAction SilentlyContinue}
  Start-Sleep -Milliseconds 350
}
function Install-Owned([string]$setup,[string]$where,[string]$case) {
  if(!$where.StartsWith($rt+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'invalid guest test path'}
  $log=Join-Path $rt ("setup-"+$case+".log")
  $proc=Start-Process -FilePath $setup -ArgumentList @('/VERYSILENT','/NORESTART','/CURRENTUSER','/SUPPRESSMSGBOXES',
     ('/DIR="'+$where+'"'),('/LOG="'+$log+'"')) -PassThru
  if(!$proc.WaitForExit(120000)){throw 'exact Setup timed out'}
  $exe=Join-Path $where 'AFMediaBar.exe'
  $programs=[Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
  $links=@(Get-ChildItem $programs -Filter Melos.lnk -Recurse -File -ErrorAction SilentlyContinue)
  $link=$null
  foreach($k in $links){
    $s=(New-Object -ComObject WScript.Shell).CreateShortcut($k.FullName)
    if($s.TargetPath -eq $exe -and !$s.Arguments){$link=$k.FullName}
  }
  $observed=@()
  if(Test-Path -LiteralPath $log){
     $observed=@(Select-String -LiteralPath $log -Pattern 'Runtime prerequisite check:|Installation process succeeded|Setup exit code' |
          ForEach-Object {$_.Line.Trim()} | Select-Object -Last 5)
  }
  Report 'setup' ([ordered]@{test=$case;mode='official silent current (standard) user; prerequisite download deliberately not attempted';
    exit=$proc.ExitCode;exactExePresent=(Test-Path -LiteralPath $exe);actualShortcutVerified=[bool]$link;checks=$observed;
    displayedVersion=if(Test-Path -LiteralPath $exe){(Get-Item -LiteralPath $exe).VersionInfo.ProductVersion}else{$null}
  })
  if($proc.ExitCode -ne 0 -or !$link -or !(Test-Path -LiteralPath $exe)){throw ('Setup did not complete: '+$case)}
  return [pscustomobject]@{Exe=$exe;Link=$link;Dir=$where}
}
function Uninstall-Owned([string]$folder) {
  if(!$folder.StartsWith($rt+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'invalid guest test path'}
  $p=Start-Process -FilePath (Join-Path $folder 'unins000.exe') -ArgumentList @('/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES') -PassThru
  if(!$p.WaitForExit(75000) -or $p.ExitCode -ne 0) {throw 'own test uninstaller did not complete'}
}
try {
  $reg='HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
  $patchFile=Join-Path $env:ProgramData 'MelosDisposableQaPatch\current.json'
  $interval=[Diagnostics.Stopwatch]::StartNew()
  $prev=''
  Report 'patch_gate_enter' @{baselineBuild=(Get-ItemPropertyValue $reg CurrentBuild);baselineUbr=(Get-ItemPropertyValue $reg UBR)}
  while((Get-ItemPropertyValue $reg UBR) -ne 2364 -and $interval.Elapsed.TotalSeconds -lt 580) {
      if(Test-Path -LiteralPath $patchFile){
          try {$gate=Get-Content -LiteralPath $patchFile -Raw|ConvertFrom-Json}catch{$gate=$null}
          if($gate -and $gate.step -ne $prev){Report 'patch_gate_progress' $gate;$prev=$gate.step}
          if($gate -and $gate.step -eq 'failed'){throw 'Official servicing did not produce the required clean patch fixture.'}
      }
      Start-Sleep -Seconds 2
  }
  if((Get-ItemPropertyValue $reg UBR) -ne 2364){throw 'Do not run product until exact Windows 22H2 UBR 2364 is independently observed.'}
  if(Test-Path -LiteralPath $patchFile){Report 'patch_gate_ready' (Get-Content -LiteralPath $patchFile -Raw|ConvertFrom-Json)}
  $null=New-Item -ItemType File -Path (Join-Path $rt 'supervisor.started') -Force
  $os=Get-CimInstance Win32_OperatingSystem
  $token=[Security.Principal.WindowsIdentity]::GetCurrent()
  $admin=([Security.Principal.WindowsPrincipal]::new($token)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
  $isAdminGroup=@($token.Groups|Where-Object {$_.Value -eq 'S-1-5-32-544'}).Count -gt 0
  $startShell=@(Get-Process Explorer -ErrorAction SilentlyContinue|Where-Object {$_.SessionId -eq (Get-Process -Id $PID).SessionId}).Count -gt 0
  $archive=Join-Path $FixtureDrive 'Melos-V1.4.2-win-x64.zip'
  $setup=Join-Path $FixtureDrive 'Melos-Setup-V1.4.2.exe'
  Report 'os' ([ordered]@{
    title=$os.Caption;build=[int]$os.BuildNumber;clientProductType=$os.ProductType;osArch=$os.OSArchitecture;
    is64BitPowershell=[Environment]::Is64BitProcess;edition=(Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'EditionID');
    displayVersion=(Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'DisplayVersion');
    ubr=(Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'UBR');
    standardAccountCreatedByEvaluationFixture=($env:USERNAME -eq 'MelosLabTester' -and !$admin -and !$isAdminGroup);
    actualExplorerSession=$startShell;network='none (QEMU has no NIC)';vcAndWv2=(StandardPrereqs)
  })
  if ($os.BuildNumber -ne 19045 -or $os.ProductType -ne 1 -or !$startShell -or $admin -or $isAdminGroup -or
    $env:USERNAME -ne 'MelosLabTester' -or $os.OSArchitecture -notmatch '64') {throw 'Not the specified genuine 19045 x64 client and ordinary Explorer user fixture'}
  if (Test-Path "$env:LOCALAPPDATA\AFMediaBar") {throw 'Guest default user history is not empty'}
  $required=@{$archive='61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2';
   $setup='5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1'}
  foreach ($f in $required.Keys) {if ((Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash -ne $required[$f]){throw 'official asset SHA mismatch in guest'}}
  $portableRoot=Join-Path $rt 'portable'
  Expand-Archive -LiteralPath $archive -DestinationPath $portableRoot
  $files=@(Get-ChildItem -LiteralPath $portableRoot -Filter AFMediaBar.exe -Recurse -File)
  if($files.Count -ne 1){throw 'official ZIP has no unique installed executable'}
  $portable=$files[0].FullName
  Run-Startup 'unmodified official portable first run' $portable $portable (Join-Path $rt 'fresh-portable-profile')

  $first=Install-Owned $setup (Join-Path $rt 'fresh install') 'fresh142'
  Run-Startup 'unmodified official Setup 1.4.2 fresh first click' $first.Exe $first.Link (Join-Path $rt 'fresh-setup-profile')
  Report 'complete' 'Fresh exact V1.4.2 portable and Setup under stock 19045.2364; Microsoft runtime provenance is its independent run.'

} catch {
  Report 'harness_inconclusive' (($_ | Out-String).Trim())
} finally {
   Report 'MELOSQA_DONE' 'Complete or explicit inconclusive; read each row, not the job result alone'
   if($serial){$serial.Dispose()}
}
} |
       ForEach-Object {@{name=$_.ModuleName;fileVersion=$_.FileVersionInfo.FileVersion}})}else{@()};
    sampleSeconds=[Math]::Round($stopwatch.Elapsed.TotalSeconds,1)
  })
  foreach($p in @(Get-Owned $file)){Stop-Process -Id $p.Id -ErrorAction SilentlyContinue}
  Start-Sleep -Milliseconds 350
}
function Install-Owned([string]$setup,[string]$where,[string]$case) {
  if(!$where.StartsWith($rt+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'invalid guest test path'}
  $log=Join-Path $rt ("setup-"+$case+".log")
  $proc=Start-Process -FilePath $setup -ArgumentList @('/VERYSILENT','/NORESTART','/CURRENTUSER','/SUPPRESSMSGBOXES',
     ('/DIR="'+$where+'"'),('/LOG="'+$log+'"')) -PassThru
  if(!$proc.WaitForExit(120000)){throw 'exact Setup timed out'}
  $exe=Join-Path $where 'AFMediaBar.exe'
  $programs=[Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
  $links=@(Get-ChildItem $programs -Filter Melos.lnk -Recurse -File -ErrorAction SilentlyContinue)
  $link=$null
  foreach($k in $links){
    $s=(New-Object -ComObject WScript.Shell).CreateShortcut($k.FullName)
    if($s.TargetPath -eq $exe -and !$s.Arguments){$link=$k.FullName}
  }
  $observed=@()
  if(Test-Path -LiteralPath $log){
     $observed=@(Select-String -LiteralPath $log -Pattern 'Runtime prerequisite check:|Installation process succeeded|Setup exit code' |
          ForEach-Object {$_.Line.Trim()} | Select-Object -Last 5)
  }
  Report 'setup' ([ordered]@{test=$case;mode='official silent current (standard) user; prerequisite download deliberately not attempted';
    exit=$proc.ExitCode;exactExePresent=(Test-Path -LiteralPath $exe);actualShortcutVerified=[bool]$link;checks=$observed;
    displayedVersion=if(Test-Path -LiteralPath $exe){(Get-Item -LiteralPath $exe).VersionInfo.ProductVersion}else{$null}
  })
  if($proc.ExitCode -ne 0 -or !$link -or !(Test-Path -LiteralPath $exe)){throw ('Setup did not complete: '+$case)}
  return [pscustomobject]@{Exe=$exe;Link=$link;Dir=$where}
}
function Uninstall-Owned([string]$folder) {
  if(!$folder.StartsWith($rt+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'invalid guest test path'}
  $p=Start-Process -FilePath (Join-Path $folder 'unins000.exe') -ArgumentList @('/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES') -PassThru
  if(!$p.WaitForExit(75000) -or $p.ExitCode -ne 0) {throw 'own test uninstaller did not complete'}
}
try {
  $reg='HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
  $patchFile=Join-Path $env:ProgramData 'MelosDisposableQaPatch\current.json'
  $interval=[Diagnostics.Stopwatch]::StartNew()
  $prev=''
  Report 'patch_gate_enter' @{baselineBuild=(Get-ItemPropertyValue $reg CurrentBuild);baselineUbr=(Get-ItemPropertyValue $reg UBR)}
  while((Get-ItemPropertyValue $reg UBR) -ne 2364 -and $interval.Elapsed.TotalSeconds -lt 580) {
      if(Test-Path -LiteralPath $patchFile){
          try {$gate=Get-Content -LiteralPath $patchFile -Raw|ConvertFrom-Json}catch{$gate=$null}
          if($gate -and $gate.step -ne $prev){Report 'patch_gate_progress' $gate;$prev=$gate.step}
          if($gate -and $gate.step -eq 'failed'){throw 'Official servicing did not produce the required clean patch fixture.'}
      }
      Start-Sleep -Seconds 2
  }
  if((Get-ItemPropertyValue $reg UBR) -ne 2364){throw 'Do not run product until exact Windows 22H2 UBR 2364 is independently observed.'}
  if(Test-Path -LiteralPath $patchFile){Report 'patch_gate_ready' (Get-Content -LiteralPath $patchFile -Raw|ConvertFrom-Json)}
  $null=New-Item -ItemType File -Path (Join-Path $rt 'supervisor.started') -Force
  $os=Get-CimInstance Win32_OperatingSystem
  $token=[Security.Principal.WindowsIdentity]::GetCurrent()
  $admin=([Security.Principal.WindowsPrincipal]::new($token)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
  $isAdminGroup=@($token.Groups|Where-Object {$_.Value -eq 'S-1-5-32-544'}).Count -gt 0
  $startShell=@(Get-Process Explorer -ErrorAction SilentlyContinue|Where-Object {$_.SessionId -eq (Get-Process -Id $PID).SessionId}).Count -gt 0
  $archive=Join-Path $FixtureDrive 'Melos-V1.4.2-win-x64.zip'
  $setup=Join-Path $FixtureDrive 'Melos-Setup-V1.4.2.exe'
  Report 'os' ([ordered]@{
    title=$os.Caption;build=[int]$os.BuildNumber;clientProductType=$os.ProductType;osArch=$os.OSArchitecture;
    is64BitPowershell=[Environment]::Is64BitProcess;edition=(Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'EditionID');
    displayVersion=(Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'DisplayVersion');
    ubr=(Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' 'UBR');
    standardAccountCreatedByEvaluationFixture=($env:USERNAME -eq 'MelosLabTester' -and !$admin -and !$isAdminGroup);
    actualExplorerSession=$startShell;network='none (QEMU has no NIC)';vcAndWv2=(StandardPrereqs)
  })
  if ($os.BuildNumber -ne 19045 -or $os.ProductType -ne 1 -or !$startShell -or $admin -or $isAdminGroup -or
    $env:USERNAME -ne 'MelosLabTester' -or $os.OSArchitecture -notmatch '64') {throw 'Not the specified genuine 19045 x64 client and ordinary Explorer user fixture'}
  if (Test-Path "$env:LOCALAPPDATA\AFMediaBar") {throw 'Guest default user history is not empty'}
  $required=@{$archive='61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2';
   $setup='5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1'}
  foreach ($f in $required.Keys) {if ((Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash -ne $required[$f]){throw 'official asset SHA mismatch in guest'}}
  $portableRoot=Join-Path $rt 'portable'
  Expand-Archive -LiteralPath $archive -DestinationPath $portableRoot
  $files=@(Get-ChildItem -LiteralPath $portableRoot -Filter AFMediaBar.exe -Recurse -File)
  if($files.Count -ne 1){throw 'official ZIP has no unique installed executable'}
  $portable=$files[0].FullName
  Run-Startup 'unmodified official portable first run' $portable $portable (Join-Path $rt 'fresh-portable-profile')

  $first=Install-Owned $setup (Join-Path $rt 'fresh install') 'fresh142'
  Run-Startup 'unmodified official Setup 1.4.2 fresh first click' $first.Exe $first.Link (Join-Path $rt 'fresh-setup-profile')
  Report 'complete' 'Fresh exact V1.4.2 portable and Setup under stock 19045.2364; Microsoft runtime provenance is its independent run.'

} catch {
  Report 'harness_inconclusive' (($_ | Out-String).Trim())
} finally {
   Report 'MELOSQA_DONE' 'Complete or explicit inconclusive; read each row, not the job result alone'
   if($serial){$serial.Dispose()}
}
