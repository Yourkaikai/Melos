param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'This probes official binaries only on a disposable GitHub-hosted Windows environment.'
}
$candidateUpgrade = Join-Path $PSScriptRoot 'CandidateUpgrade.ps1'
if (Test-Path -LiteralPath $candidateUpgrade) {
    & $candidateUpgrade -Evidence $Evidence
    return
}
$os=Get-CimInstance Win32_OperatingSystem
$build=[int]$os.BuildNumber
$root=Join-Path $env:RUNNER_TEMP ('own-melos-package-smoke-'+[Guid]::NewGuid().ToString('N'))
$downloads=Join-Path $root 'downloads'
New-Item -ItemType Directory -Path $Evidence,$downloads -Force | Out-Null
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
$userAdmin=[Security.Principal.WindowsPrincipal]::new($identity).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$ownerSession=(Get-Process -Id $PID).SessionId
$original=$env:AFMEDIABAR_DATA_DIR
$probeStart=Get-Date
$entries=[Collections.Generic.List[object]]::new()
$firewallNames=[Collections.Generic.List[string]]::new()
$exit=0

function Emit([string]$key,$value) {
    $entries.Add([ordered]@{key=$key; result=$value})
    Write-Host ('PACKAGE_BOOT_QA '+($entries[$entries.Count-1] | ConvertTo-Json -Depth 12 -Compress))
}
function Get-RegVersion([Microsoft.Win32.RegistryHive]$hive,[Microsoft.Win32.RegistryView]$view,[string]$path) {
    $h=[Microsoft.Win32.RegistryKey]::OpenBaseKey($hive,$view)
    try {
        $p=$h.OpenSubKey($path)
        if (!$p) { return $null }
        try {
            return [ordered]@{Installed=$p.GetValue('Installed');Major=$p.GetValue('Major');Minor=$p.GetValue('Minor');Product=$p.GetValue('pv')}
        } finally {$p.Dispose()}
    } finally {$h.Dispose()}
}
function Find-AppAt([string]$file) {
    return @(Get-Process -Name AFMediaBar -ErrorAction SilentlyContinue | Where-Object {
        $_.SessionId -eq $ownerSession -and
        [StringComparer]::OrdinalIgnoreCase.Equals($_.Path,$file)
    })
}
function Bound-File([string]$file) {
    if (![IO.Path]::GetFullPath($file).StartsWith($root+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Refusing to use a file outside the owned lab'
    }
}
function Block-Only([string]$path) {
    Bound-File $path
    $name='Melos package probe '+[Guid]::NewGuid().ToString('N')
    New-NetFirewallRule -DisplayName $name -Direction Outbound -Action Block -Profile Any -Program $path | Out-Null
    $firewallNames.Add($name)
}
function Fetch-Verified([string]$asset,[string]$tag,[string]$hash) {
    $dst=Join-Path $downloads $asset
    $url="https://github.com/Yourkaikai/Melos/releases/download/$tag/$asset"
    & curl.exe --proto '=https' --tlsv1.2 --fail --location --retry 2 --silent --show-error --max-time 240 -o $dst $url
    if ($LASTEXITCODE) { throw "Official download failed for $asset" }
    $actual=(Get-FileHash -Algorithm SHA256 -LiteralPath $dst).Hash
    if ($actual -ne $hash) { throw "Wrong official SHA256 for $asset" }
    return $dst
}
function Install-Package([string]$setup,[string]$to,[string]$tag,[string]$mode) {
    Bound-File $setup
    Bound-File $to
    $log=Join-Path $Evidence ('setup-'+$tag+'-'+$mode+'.log')
    $arg=@('/VERYSILENT','/CURRENTUSER','/NORESTART','/SUPPRESSMSGBOXES','/TASKS=desktopicon',
        "/DIR=""$to""","/LOG=""$log""")
    # This is intentionally the official silent path. It is not evidence that the interactive
    # prerequisite wizard repaired a machine, and does not execute prerequisite download helpers.
    $p=Start-Process -FilePath $setup -ArgumentList $arg -PassThru -Wait
    $exe=Join-Path $to 'AFMediaBar.exe'
    $manifest=([Environment]::GetFolderPath([Environment+SpecialFolder]::Programs))
    $lnk=Join-Path $manifest 'Melos\Melos.lnk'
    $native=@(Get-ChildItem -LiteralPath $to -Filter *.dll -File | Sort-Object Name | ForEach-Object Name)
    $setupObservations=@(Select-String -LiteralPath $log -Pattern 'Runtime prerequisite check:|Installation process succeeded|Setup exit code' |
        ForEach-Object {$_.Line.Trim()} | Select-Object -Last 5)
    if ($p.ExitCode -ne 0 -or !(Test-Path -LiteralPath $exe) -or
        $native -notcontains 'wpfgfx_cor3.dll' -or $native -notcontains 'WebView2Loader.dll') {
        throw "Official Setup $tag did not finish with the native payload (exit $($p.ExitCode))"
    }
    if (!(Test-Path -LiteralPath $lnk)) {
        $direct=@(Get-ChildItem -LiteralPath $manifest -Filter Melos.lnk -File -Recurse -ErrorAction SilentlyContinue)
        if ($direct.Count -ne 1) { throw 'Missing or ambiguous current-user Start menu shortcut' }
        $lnk=$direct[0].FullName
    }
    $shortcut=(New-Object -ComObject WScript.Shell).CreateShortcut($lnk)
    if (![StringComparer]::OrdinalIgnoreCase.Equals($shortcut.TargetPath,$exe) -or $shortcut.Arguments) {
        throw 'Actual generated shortcut does not resolve to the expected official target without hidden startup flags'
    }
    Emit ("installed "+$mode) ([ordered]@{
      tag=$tag; mode='official silent per-user; no automatic restart, no prerequisites downloaded';
      exit=$p.ExitCode; exeProduct=(Get-Item -LiteralPath $exe).VersionInfo.ProductVersion;
      registeredShortcutTargetMatches=$true; noBackgroundShortcutFlags=$true; dlls=$native;
      installerObservations=$setupObservations
    })
    return [pscustomobject]@{Exe=$exe; Shortcut=$lnk; Dir=$to}
}

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class OwnedWindowsSmoke {
  public sealed class Info {
    public string Class {get;set;}
    public string Title {get;set;}
    public long Hwnd {get;set;}
    public bool Responsive {get;set;}
  }
  private delegate bool EnumProc(IntPtr hwnd, IntPtr data);
  [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr data);
  [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
  [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd,StringBuilder box,int max);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd,StringBuilder box,int max);
  [DllImport("user32.dll", SetLastError=true)] private static extern IntPtr SendMessageTimeout(IntPtr hwnd,uint msg,IntPtr w,IntPtr l,uint flags,uint timeout,out UIntPtr result);
  public static Info[] Visible(uint ownedPid) {
    var values=new List<Info>();
    EnumWindows((hwnd, _) => {
      GetWindowThreadProcessId(hwnd,out uint owner);
      if (owner!=ownedPid || !IsWindowVisible(hwnd)) return true;
      var t=new StringBuilder(200); var c=new StringBuilder(200);
      GetWindowText(hwnd,t,t.Capacity); GetClassName(hwnd,c,c.Capacity);
      bool responds=SendMessageTimeout(hwnd,0,IntPtr.Zero,IntPtr.Zero,2,160,out _dummy)!=IntPtr.Zero;
      values.Add(new Info {Class=c.ToString(),Title=t.ToString(),Hwnd=hwnd.ToInt64(),Responsive=responds});
      return true;
    }, IntPtr.Zero);
    return values.ToArray();
  }
  private static UIntPtr _dummy;
}
'@

$uiaProbe=Join-Path $root 'read-own-settings-uia.ps1'
@'
param([long]$Hwnd,[int]$OwnPid)
try {
  Add-Type -AssemblyName UIAutomationClient
  Add-Type -AssemblyName UIAutomationTypes
  $root=[System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Hwnd)
  if (!$root -or $root.Current.ProcessId -ne $OwnPid) {exit 5}
  $condition=[System.Windows.Automation.PropertyCondition]::new(
      [System.Windows.Automation.AutomationElement]::AutomationIdProperty,'SearchInput')
  $edit=$root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
  if (!$edit) {
    $name=[System.Windows.Automation.AutomationElement]::NameProperty
    $condition=[System.Windows.Automation.OrCondition]::new(
      [System.Windows.Automation.PropertyCondition]::new($name,'Search settings'),
      [System.Windows.Automation.PropertyCondition]::new($name,'搜索设置'),
      [System.Windows.Automation.PropertyCondition]::new($name,'搜尋設定'))
    $edit=$root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
  }
  if (!$edit -or $edit.Current.ProcessId -ne $OwnPid -or $edit.Current.ControlType -ne [System.Windows.Automation.ControlType]::Edit) {exit 4}
  exit 0
} catch {exit 6}
'@ | Set-Content -LiteralPath $uiaProbe -Encoding utf8BOM

function Has-RealSettingsWindow($w,[int]$ownedPid) {
  $pwsh5=Join-Path $env:windir 'System32\WindowsPowerShell\v1.0\powershell.exe'
  $p=Start-Process -FilePath $pwsh5 -ArgumentList @('-NoProfile','-NonInteractive','-ExecutionPolicy','Bypass',
       '-File',('"' + $uiaProbe + '"'),'-Hwnd',[string]$w.Hwnd,'-OwnPid',[string]$ownedPid) -WindowStyle Hidden -PassThru
  if (!$p.WaitForExit(4500)) {Stop-Process -Id $p.Id -ErrorAction SilentlyContinue;return $false}
  return $p.ExitCode -eq 0
}
function Startup-Witness([string]$mode,[string]$file,[string]$entry,[string]$profile,[switch]$NoDuplicate) {
    Bound-File $file
    Bound-File $profile
    if (@(Find-AppAt $file).Count -ne 0) { throw "Baseline not empty for $mode" }
    $env:AFMEDIABAR_DATA_DIR=$profile
    $t=[Diagnostics.Stopwatch]::StartNew()
    $initialAppLog=Test-Path (Join-Path $profile 'logs\app.log')
    $spawn=$null
    $launchError=$null
    try {
        $spawn=Start-Process -FilePath $entry -WorkingDirectory (Split-Path $file -Parent) -PassThru -ErrorAction Stop
    } catch { $launchError=$_.Exception.GetType().Name }
    $run=$null
    while ($t.Elapsed.TotalSeconds -lt 8 -and !$run) {
      $match=@(Find-AppAt $file)
      if ($match.Count -eq 1) {$run=$match[0];break}
      if ($spawn -and $spawn.HasExited) {break}
      Start-Sleep -Milliseconds 160
    }
    if ($run) { Start-Sleep -Milliseconds 6000 }
    $live=@(Find-AppAt $file)
    $state=if ($live.Count -eq 1 -and $run -and $live[0].Id -eq $run.Id) {'same-process-stays'} elseif ($run -or $spawn) {'exited/other'} else {'spawn-not-observed'}
    $ownWindows=@()
    $dupCode=$null
    $secondaryExitedReal=$null
    $settingsVisible=$null
    if ($state -eq 'same-process-stays') {
      $primary=$live[0]
      $ownWindows=@([OwnedWindowsSmoke]::Visible($primary.Id))
      if (!$NoDuplicate) {
        # Two more clicks are a single-instance test, not independent startups. First actual shortcut
        # (when installed), then the observed same absolute program to independently read its exit code.
        if ($entry -ne $file) { Start-Process -FilePath $entry -WorkingDirectory (Split-Path $file -Parent) -ErrorAction Stop }
        $secondary=Start-Process -FilePath $file -WorkingDirectory (Split-Path $file -Parent) -PassThru
        $secondaryExitedReal=$secondary.WaitForExit(7000)
        if ($secondaryExitedReal) {$dupCode=$secondary.ExitCode}
        $settingsVisible=$false
        for ($r=0;$r -lt 5 -and !$settingsVisible;$r++) {
          $now=@([OwnedWindowsSmoke]::Visible($primary.Id) | Where-Object {$_.Responsive -and $_.Title})
          foreach ($w in $now) {
            if (Has-RealSettingsWindow $w $primary.Id) {$settingsVisible=$true;break}
          }
          if (!$settingsVisible) { Start-Sleep -Milliseconds 250 }
        }
      }
    }
    $tail=@(Get-WinEvent -FilterHashtable @{LogName='Application';StartTime=$probeStart;Id=1000,1001,1026,33,59} -ErrorAction SilentlyContinue |
      Where-Object {$_.Message -match 'AFMediaBar[.]exe'} | Select-Object Id,ProviderName -First 10)
    $log=Test-Path (Join-Path $profile 'logs\app.log')
    $crash=Test-Path (Join-Path $profile 'logs\crash.log')
    $startLogMarker=$false
    if ($log) {$startLogMarker=@(Select-String -LiteralPath (Join-Path $profile 'logs\app.log') -Pattern 'Session start|会话开始|Melos version|.NET 10' -ErrorAction SilentlyContinue).Count -gt 0}
    $sole=@(Find-AppAt $file).Count
    $capturedCode=$null
    if ($spawn -and $spawn.HasExited) { $capturedCode=$spawn.ExitCode }
    Emit $mode ([ordered]@{
      entry=if ($file -eq $entry) {'exact PE'}else{'Windows ShellExecute of real installed .lnk'};
      sameProcess=$state; launcherExit=$capturedCode; launchError=$launchError; samePathProcessCount=$sole;
      observedSeconds=[Math]::Round($t.Elapsed.TotalSeconds,2); initialAppLog=$initialAppLog; appLog=$log; startupMarker=$startLogMarker;
      crashLog=$crash; windowsAtFirstClick=@($ownWindows|ForEach-Object {@{hasTitle=[bool]$_.Title;class=$_.Class;responsive=$_.Responsive;productTitle=$_.Title}});
      duplicateExited=$secondaryExitedReal; duplicateExit=$dupCode; responsiveSettingsAfterRepeat=$settingsVisible;settingsIdentity='existing WPF SearchInput via owned HWND/UI Automation, not window title';
      syntheticRunEventTypes=$tail
    })
    foreach ($process in @(Find-AppAt $file)) { Stop-Process -Id $process.Id -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 350
    if ($state -ne 'same-process-stays' -or !$log -or $crash -or (!$NoDuplicate -and
       ($secondaryExitedReal -ne $true -or $dupCode -ne 0 -or $sole -ne 1 -or $settingsVisible -ne $true))) {
      throw "Not a clean positive startup witness for $mode; see exact recorded state"
    }
}
function Remove-OwnInstall([string]$where) {
    Bound-File $where
    $un=Join-Path $where 'unins000.exe'
    if (!(Test-Path -LiteralPath $un)) { throw 'Owned install does not contain an official uninstaller' }
    $p=Start-Process -FilePath $un -ArgumentList @('/VERYSILENT','/NORESTART','/SUPPRESSMSGBOXES') -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw 'Owned uninstallation did not complete' }
}
try {
  $hklm=[Microsoft.Win32.RegistryHive]::LocalMachine
  $hkcu=[Microsoft.Win32.RegistryHive]::CurrentUser
  $v32=[Microsoft.Win32.RegistryView]::Registry32
  $v64=[Microsoft.Win32.RegistryView]::Registry64
  $vcpath='SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64'
  $wvpath='SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
  $runtime=[ordered]@{
    vc64=(Get-RegVersion $hklm $v64 $vcpath);
    vc32=(Get-RegVersion $hklm $v32 $vcpath);
    wv32=(Get-RegVersion $hklm $v32 $wvpath);
    wvUser=(Get-RegVersion $hkcu $v64 $wvpath);
    runtimeDlls=@('vcruntime140.dll','vcruntime140_1.dll','msvcp140.dll','ucrtbase.dll'|ForEach-Object {
      $f=Join-Path $env:windir ('System32\'+$_)
      [ordered]@{name=$_;isPresent=(Test-Path -LiteralPath $f);version=if(Test-Path -LiteralPath $f){(Get-Item -LiteralPath $f).VersionInfo.FileVersion}else{$null}}
    })
  }
  Emit 'machine' ([ordered]@{caption=$os.Caption;build=$build;productType=$os.ProductType;
    genuineWin10_22H2_x64=($build -eq 19045 -and $os.ProductType -eq 1 -and [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'X64');
    elevatedAdminToken=$userAdmin; scope='isolated GHA only; current-user install is not proof of standard/non-admin rights';runtime=$runtime})
  if ((Get-Process AFMediaBar -ErrorAction SilentlyContinue) -or (Test-Path "$env:LOCALAPPDATA\AFMediaBar")) {throw 'Not a clean test runner'}
  $official=Fetch-Verified 'Melos-Setup-V1.4.2.exe' 'V1.4.2' '5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1'
  $portableZip=Fetch-Verified 'Melos-V1.4.2-win-x64.zip' 'V1.4.2' '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
  $older=Fetch-Verified 'Melos-Setup-V1.4.1.exe' 'V1.4.1' '710a1d7ec636f698f2057b63c9ed2a736ba9c79efeda61c37c729e23f71aea0a'
  Emit 'official-artifacts' ([ordered]@{
    exactPublishedHashesVerified=$true;
    setupSignature=(Get-AuthenticodeSignature -LiteralPath $official).Status.ToString();
    noUnverifiedRuntimeInstallation=$true
  })
  $portable=Join-Path $root 'portable'
  Expand-Archive -LiteralPath $portableZip -DestinationPath $portable
  $exes=@(Get-ChildItem -LiteralPath $portable -Filter AFMediaBar.exe -File -Recurse)
  if ($exes.Count -ne 1) {throw 'Not exactly one intended executable in the official extracted archive'}
  $portableExe=$exes[0].FullName
  Block-Only $portableExe
  foreach ($a in @('wpfgfx_cor3.dll','WebView2Loader.dll','PresentationNative_cor3.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $exes[0].DirectoryName $a))) { throw "Published portable is missing companion $a" }
  }
  $resultErrors=[Collections.Generic.List[string]]::new()
  try { Startup-Witness 'portable fresh profile' $portableExe $portableExe (Join-Path $root 'data-portable') }
  catch { $resultErrors.Add($_.Exception.Message) }
  $install=Install-Package $official (Join-Path $root 'fresh install') 'V1.4.2' 'first'
  Block-Only $install.Exe
  $pDir=Split-Path $portableExe -Parent
  $pList=@(Get-ChildItem -LiteralPath $pDir -Filter *.dll -File | ForEach-Object Name | Sort-Object)
  $sList=@(Get-ChildItem -LiteralPath $install.Dir -Filter *.dll -File | ForEach-Object Name | Sort-Object)
  $payload=@('AFMediaBar.exe') + $pList
  $diff=@()
  if (Compare-Object $pList $sList) { $diff+= 'dll file sets differ' }
  foreach ($base in $payload) {
    if (!(Test-Path (Join-Path $install.Dir $base)) -or
       (Get-FileHash (Join-Path $install.Dir $base)).Hash -ne (Get-FileHash (Join-Path $pDir $base)).Hash) { $diff+=$base }
  }
  Emit 'package payload parity' @{matchingPEandAdjacentDLLs=($diff.Count -eq 0);tested=$payload.Count;differences=$diff}
  try { Startup-Witness 'Setup fresh actual Start menu shortcut' $install.Exe $install.Shortcut (Join-Path $root 'data-install') }
  catch { $resultErrors.Add($_.Exception.Message) }
  Remove-OwnInstall $install.Dir
  $old=Install-Package $older (Join-Path $root 'same overlay dir') 'V1.4.1' 'overlay-before'
  Block-Only $old.Exe
  $profile=Join-Path $root 'data-overlay'
  try { Startup-Witness 'original V1.4.1 pre-overlay from shortcut' $old.Exe $old.Shortcut $profile -NoDuplicate }
  catch { $resultErrors.Add($_.Exception.Message) }
  if (!(Test-Path -LiteralPath $profile)) { New-Item -ItemType Directory -Path $profile -Force | Out-Null }
  $marker=Join-Path $profile 'QA_ONLY-persistent-settings-directory.marker'
  'Golden startup test fixture, not actual user data.' | Set-Content -LiteralPath $marker -Encoding utf8NoBOM
  $fresh=Install-Package $official $old.Dir 'V1.4.2' 'overlay-after'
  if (!(Test-Path -LiteralPath $marker) -or (Get-FileHash $fresh.Exe).Hash -ne (Get-FileHash $portableExe).Hash) {
     $resultErrors.Add('1.4.1 to 1.4.2 installed overlay did not keep the synthetic profile sentinel or did not install the exact new binary')
  }
  try { Startup-Witness 'V1.4.1 to V1.4.2 overlay real shortcut' $fresh.Exe $fresh.Shortcut $profile }
  catch { $resultErrors.Add($_.Exception.Message) }
  Remove-OwnInstall $fresh.Dir
  if ($diff.Count) {$resultErrors.Add('Official Setup and ZIP extracted payloads differ; inspect pinning before concluding parity')}
  if ($resultErrors.Count) { $exit=3; Emit 'not-all-verified' $resultErrors.ToArray() }
} catch {
  $exit=2
  Emit 'failure' (($_ | Out-String).Trim())
} finally {
  foreach ($process in @(Get-Process -Name AFMediaBar -ErrorAction SilentlyContinue)) {
    if ($process.SessionId -eq $ownerSession -and $process.Path -and $process.Path.StartsWith($root+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
      Stop-Process -Id $process.Id -ErrorAction SilentlyContinue
    }
  }
  foreach ($name in $firewallNames) { Remove-NetFirewallRule -DisplayName $name -ErrorAction SilentlyContinue }
  $env:AFMEDIABAR_DATA_DIR=$original
  Write-Output ('Finish status '+$exit)
  $entries | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $Evidence 'observations.json') -Encoding utf8NoBOM
  Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
exit $exit
