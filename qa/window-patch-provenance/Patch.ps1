$ErrorActionPreference='Stop'
if($env:COMPUTERNAME -ine 'MELOS-QA-10' -or [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne 'S-1-5-18' -or (Get-CimInstance Win32_OperatingSystem).BuildNumber -ne '19045') {exit 34}
$folder=Join-Path $env:ProgramData 'MelosDisposableQaPatch'
$null=New-Item -ItemType Directory -Path $folder -Force
$receipt=Join-Path $folder 'current.json'
$history=Join-Path $folder 'history.ndjson'
$reg='HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
function Emit($step,$extra) {
  $row=[ordered]@{step=$step;build=(Get-ItemPropertyValue $reg CurrentBuild);ubr=(Get-ItemPropertyValue $reg UBR);detail=$extra}
  $line=($row|ConvertTo-Json -Compress -Depth 5)
  $line | Add-Content -LiteralPath $history -Encoding UTF8
  $temp=Join-Path $folder 'new.json';$line|Set-Content -LiteralPath $temp -Encoding UTF8
  Move-Item -LiteralPath $temp -Destination $receipt -Force
}
try {
  if((Get-ItemPropertyValue $reg UBR) -eq 2364){Emit 'stock_patch_ready' 'Observed registry build and patch after the OS completed servicing.';exit 0}
  if(Test-Path -LiteralPath (Join-Path $folder 'attempt.marker')){Emit 'failed' 'The one stock servicing attempt did not yield the expected revision after reboot.';exit 24}
  if((Get-ItemPropertyValue $reg UBR) -ne 2006){throw 'Only known pristine 19045.2006 is allowed to be serviced.'}
  $msu=$null
  foreach($letter in @('D','E','F','G','H','I','J','K','L','M')){
    $root=$letter+':\'
    if(Test-Path -LiteralPath (Join-Path $root 'MELOSQA.TAG')){
      $msu=Join-Path $root 'Win10-22H2-KB5021233-x64.msu';break
    }
  }
  if(!$msu -or !(Test-Path -LiteralPath $msu -PathType Leaf)){throw 'Microsoft optical fixture absent.'}
  if((Get-Item -LiteralPath $msu).Length -ne 726217795 -or (Get-FileHash -LiteralPath $msu -Algorithm SHA1).Hash -ine '00bbf75a829a2cb4f37e4a2b876ea9503acfaf4d'){throw 'Exact file does not match public Microsoft Catalog digest/size.'}
  $null=New-Item -ItemType File -LiteralPath (Join-Path $folder 'attempt.marker') -Force
  $wusa=Join-Path $env:windir 'System32\wusa.exe'
  if((Get-AuthenticodeSignature -LiteralPath $wusa).Status -ne 'Valid'){throw 'Built-in Windows Update installer trust could not be verified.'}
  Emit 'stock_wusa_running' 'No test signing, policy override, altered service config, or guest network.'
  $proc=Start-Process -FilePath $wusa -ArgumentList ('"'+$msu+'" /quiet /norestart') -PassThru
  if(!$proc.WaitForExit(450000)){throw 'Stock WUSA exceeded waiting bound.'}
  $ret=[BitConverter]::ToUInt32([BitConverter]::GetBytes([int]$proc.ExitCode),0)
  if($ret -notin 0,3010,2359302){throw ('Stock signed WUSA returned 0x{0:X8}' -f $ret)}
  Emit 'restart_pending' ('Stock signed WUSA completed with '+$ret)
  & (Join-Path $env:windir 'System32\shutdown.exe') /r /t 7 /d p:2:17 /c 'Complete official KB5021233 in the disposable 22H2 QA guest'
} catch {Emit 'failed' $_.Exception.Message;exit 25}
