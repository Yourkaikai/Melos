param([Parameter(Mandatory=$true)][string]$FixtureDrive)
$ErrorActionPreference='Stop'
$rt=Join-Path $env:LOCALAPPDATA 'OwnMelosReleaseStartupLab'
New-Item -ItemType Directory -Force -Path $rt | Out-Null
if (Test-Path (Join-Path $rt 'supervisor.started')) {exit 0}
New-Item -ItemType File -Path (Join-Path $rt 'supervisor.started') -Force | Out-Null
$rows=New-Object 'System.Collections.Generic.List[object]'
$start=Get-Date
$supervisorLog=Join-Path $env:ProgramData 'OwnMelosRuntimeLab'
$shape='baseline'
$uiAvailable=$true
try {
  Add-Type -AssemblyName UIAutomationClient
  Add-Type -AssemblyName UIAutomationTypes
} catch {$uiAvailable=$false}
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
    $state+= [ordered]@{exists=($null -ne $a);major=$a.Major;minor=$a.Minor;installed=$a.Installed;version=$a.Version;webVersion=$a.pv}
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
        public long Hwnd {get;set;}
        public bool IsForeground {get;set;}
    }
    private delegate bool Callback(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Callback fn, IntPtr unused);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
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
           report.Add(new Record{Title=title.ToString(),Kind=cls.ToString(),Hwnd=h.ToInt64(),IsForeground=GetForegroundWindow()==h,
                Responds=SendMessageTimeout(h,0,IntPtr.Zero,IntPtr.Zero,2,150,out ok)!=IntPtr.Zero});
           return true;
        },IntPtr.Zero);
        return report.ToArray();
    }
}
'@
function Own-SettingsIdentity([int]$owner, $win) {
  if (!$uiAvailable -or !$win.Responds -or !$win.Hwnd) {return $null}
  try {
    $root=[System.Windows.Automation.AutomationElement]::FromHandle([IntPtr][int64]$win.Hwnd)
    if (!$root -or $root.Current.ProcessId -ne $owner) {return $null}
    $id=[System.Windows.Automation.AutomationElement]::AutomationIdProperty
    $class=[System.Windows.Automation.AutomationElement]::ControlTypeProperty
    $ct=[System.Windows.Automation.ControlType]::Edit
    $cond=[System.Windows.Automation.PropertyCondition]::new($id,'SearchInput')
    $hit=$root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$cond)
    if (!$hit) {
       $edits=$root.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new($class,$ct))
       foreach($candidate in $edits){
          if($candidate.Current.Name -match '^Search settings|^搜索设置|^搜尋設定'){$hit=$candidate;break}
       }
    }
    if(!$hit -or $hit.Current.ProcessId -ne $owner -or $hit.Current.ControlType -ne $ct -or
       $hit.Current.IsOffscreen -or $hit.Current.BoundingRectangle.Width -lt 100){return $null}
    [ordered]@{windowTitle=$win.Title;wasForeground=$win.IsForeground;automationId=$hit.Current.AutomationId;
       name=$hit.Current.Name;isEditable=($hit.Current.ControlType -eq $ct);boundsWidth=[Math]::Round($hit.Current.BoundingRectangle.Width,1)}
  } catch {return $null}
}
function Run-Startup([string]$case,[string]$file,[string]$entry,[string]$data,[switch]$ObserveSingleClickOnly) {
  $env:AFMEDIABAR_DATA_DIR=$data
  $caseBegan=Get-Date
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
  $settingsOnFirstClick=$null
  $afterActualWindows=@()
  if($still){
    $primeWindows=@([OwnWin10Native]::Visible($one.Id))
    foreach ($w in $primeWindows) {
      $settingsOnFirstClick=Own-SettingsIdentity $one.Id $w
      if($settingsOnFirstClick){break}
    }
    if (!$ObserveSingleClickOnly) {
      $second=Start-Process -FilePath $entry -WorkingDirectory (Split-Path $file -Parent) -PassThru
      if($second -and $second.WaitForExit(7500)) {$repeatExit=WinCode $second}
      for($n=0;$n -lt 19;$n++) {
        $afterActualWindows=@([OwnWin10Native]::Visible($one.Id))
        foreach($w in $afterActualWindows){
          $settings=Own-SettingsIdentity $one.Id $w
          if ($settings){break}
        }
        if ($settings){break}
        Start-Sleep -Milliseconds 210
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
  $applicationEvents=@(Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$caseBegan;Id=1000,1001,1026,33,59} -ErrorAction SilentlyContinue |
      Where-Object { $_.Message -match 'AFMediaBar\.exe'} | Select-Object Id,ProviderName -First 12)
  $disposition=if($still){'stays-same-PID'}elseif($one -or $nativeLaunch){'issued-but-did-not-stay'}else{'no-process-observed'}
  Report 'startup' ([ordered]@{
    phase=$script:shape; test=$case; entry=if($entry -eq $file){'direct exact exe'}else{'actual installed Start Menu .lnk'};
    disposition=$disposition; immediateWin32Error=$launchException; firstExit=WinCode $nativeLaunch;
    initiallyHadAppLog=$preExisting; appLog=$appLog; crashLog=$crashLog; crashSources=$crashSources;
    windowsFromFirstClick=$primeWindows; firstSettingsUiIdentity=$settingsOnFirstClick;
    windowsAfterRepeat=$afterActualWindows; repeatProcessExit=$repeatExit; originalResponsiveSettingsAfterRepeat=$settings;
    automationIdentityMethod='owned SearchInput UIA Edit; name/role/visibility, not title';
    ownImageInstances=@(Get-Owned $file).Count; events=$applicationEvents;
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
  Report 'setup' ([ordered]@{phase=$script:shape;test=$case;mode='official silent current (standard) user; prerequisite download deliberately not attempted';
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
  $os=Get-CimInstance Win32_OperatingSystem
  $token=[Security.Principal.WindowsIdentity]::GetCurrent()
  $admin=([Security.Principal.WindowsPrincipal]::new($token)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
  $isAdminGroup=@($token.Groups|Where-Object {$_.Value -eq 'S-1-5-32-544'}).Count -gt 0
  $startShell=@(Get-Process Explorer -ErrorAction SilentlyContinue|Where-Object {$_.SessionId -eq (Get-Process -Id $PID).SessionId}).Count -gt 0
  $archive=Join-Path $FixtureDrive 'Melos-V1.4.2-win-x64.zip'
  $setup=Join-Path $FixtureDrive 'Melos-Setup-V1.4.2.exe'
  $earlier=Join-Path $FixtureDrive 'Melos-Setup-V1.4.1.exe'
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
   $setup='5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1';
   $earlier='710a1d7ec636f698f2057b63c9ed2a736ba9c79efeda61c37c729e23f71aea0a'}
  foreach ($f in $required.Keys) {if ((Get-FileHash -LiteralPath $f -Algorithm SHA256).Hash -ne $required[$f]){throw 'official asset SHA mismatch in guest'}}
  $portableRoot=Join-Path $rt 'portable'
  Expand-Archive -LiteralPath $archive -DestinationPath $portableRoot
  $files=@(Get-ChildItem -LiteralPath $portableRoot -Filter AFMediaBar.exe -Recurse -File)
  if($files.Count -ne 1){throw 'official ZIP has no unique installed executable'}
  $portable=$files[0].FullName
  function Compare-Phase([string]$phase) {
    $script:shape=$phase
    $folder=Join-Path $rt $phase
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    Report 'verified_runtime_snapshot' @{phase=$phase;registered=(StandardPrereqs);uiAvailable=$uiAvailable}
    Run-Startup 'official V1.4.2 portable fresh profile' $portable $portable (Join-Path $folder 'fresh-portable-profile')
    $first=Install-Owned $setup (Join-Path $folder 'fresh install') 'fresh142'
    Run-Startup 'official V1.4.2 new Setup with actual Start Menu shortcut' $first.Exe $first.Link (Join-Path $folder 'fresh-setup-profile')
    Uninstall-Owned $first.Dir
    $old=Install-Owned $earlier (Join-Path $folder 'same overlay place') 'first141'
    $overlay=Join-Path $folder 'prior-overlay-profile'
    Run-Startup 'official V1.4.1 before overlay' $old.Exe $old.Link $overlay -ObserveSingleClickOnly
    New-Item -ItemType Directory -Force -Path $overlay | Out-Null
    'Test-only profile directory sentinel' | Set-Content (Join-Path $overlay 'qa-profile-marker.txt')
    $installed=Install-Owned $setup $old.Dir 'overlay142'
    Report 'overlay' ([ordered]@{phase=$phase;sameInstallDir=($installed.Dir -eq $old.Dir);
      syntheticProfileSentinel=(Test-Path (Join-Path $overlay 'qa-profile-marker.txt'));
      currentPayloadHashMatchesPortable=((Get-FileHash $installed.Exe).Hash -eq (Get-FileHash $portable).Hash);
      replacedVersion='V1.4.1 -> V1.4.2'})
    Run-Startup 'official V1.4.2 overlay then actual shortcut' $installed.Exe $installed.Link $overlay
    Uninstall-Owned $installed.Dir
  }
  function Await-StageFile([string]$name,[int]$sec) {
     $f=Join-Path $supervisorLog $name
     $timer=[Diagnostics.Stopwatch]::StartNew()
     while (!(Test-Path -LiteralPath $f) -and $timer.Elapsed.TotalSeconds -lt $sec) {Start-Sleep -Milliseconds 300}
     if (!(Test-Path -LiteralPath $f)){throw ('No authorized lab admin response: '+$name)}
     return (Get-Content -LiteralPath $f -Raw | ConvertFrom-Json)
  }
  function Install-PairedMicrosoftRuntime([string]$phase) {
    $ready=Await-StageFile 'admin-ready.json' 20
    if(!$ready.noUserCodeExecution){throw 'No confirmed isolated privileged helper'}
    $req=Join-Path $supervisorLog ('Signals\ask-'+$phase)
    New-Item -ItemType File -Path $req -Force | Out-Null
    $result=Await-StageFile ('result-'+$phase+'.json') 180
    Report 'microsoft_installation' $result
    if ($result.error -or !$result.executed -or $result.authenticode -ne 'Valid' -or $result.installerExit -ne 0) {
       throw ('Microsoft '+$phase+' not confirmed activated in the actual Windows snapshot; do not infer contrast.')
    }
    return (StandardPrereqs)
  }
  $baseline=StandardPrereqs
  if($baseline.vc64.exists -or $baseline.vc32.exists -or $baseline.wv2Machine.exists -or $baseline.wv2User.exists){
    throw 'Not a clean without-prerequisites base'
  }
  Compare-Phase 'no-added-runtime'
  $onlyVc=Install-PairedMicrosoftRuntime 'vc'
  if($onlyVc.vc64.installed -ne 1 -or $onlyVc.vc64.major -ne 14 -or $onlyVc.vc64.minor -ne 52 -or
     $onlyVc.wv2Machine.exists -or $onlyVc.wv2User.exists){
    Report 'mismatched_prerequisite_register' $onlyVc
    throw 'VC-only arm did not read back the planned system configuration'
  }
  Compare-Phase 'vc-only'
  $both=Install-PairedMicrosoftRuntime 'wv'
  if ($both.vc64.installed -ne 1 -or $both.wv2Machine.webVersion -ne '158.0.4370.45'){
     Report 'mismatched_prerequisite_register' $both
     throw 'Both-prerequisite arm did not read back the planned precise WebView2 version'
  }
  Compare-Phase 'both-runtimes'
  Report 'complete' 'Three separately observed cells with real Build 19045 standard-account Windows, four starts per cell. Native WebView2 Focus mode is not part of the startup comparator.'
} catch {
  Report 'harness_inconclusive' (($_ | Out-String).Trim())
} finally {
   Report 'MELOSQA_DONE' 'Complete or explicit inconclusive; read each row, not the job result alone'
   if($serial){$serial.Dispose()}
}
