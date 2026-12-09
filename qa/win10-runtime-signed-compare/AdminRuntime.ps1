$ErrorActionPreference='Stop'
$root=Join-Path $env:ProgramData 'OwnMelosRuntimeLab'
$identity=[Security.Principal.WindowsIdentity]::GetCurrent()
if (!$identity.IsSystem -or (Get-ItemPropertyValue 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' CurrentBuild) -ne '19045') {exit 3}
$media=$null
foreach($d in ('D','E','F','G','H','I','J','K','L','M')){
    if(Test-Path -LiteralPath ($d+':\MELOSQA.TAG')) {$media=$d+':\';break}
}
if(!$media){exit 4}
function Record([string]$name,$data) {
  $path=Join-Path $root $name
  $t=$path+'.writing'
  [System.IO.File]::WriteAllText($t, ($data | ConvertTo-Json -Depth 6 -Compress),
      [System.Text.UTF8Encoding]::new($false))
  Move-Item -LiteralPath $t -Destination $path -Force
}
function Install-One([string]$stage,[string]$name,[string]$sha,[string[]]$argsExact) {
  $request=Join-Path $root ('Signals\ask-'+$stage)
  $done=Join-Path $root ('result-'+$stage+'.json')
  if(Test-Path -LiteralPath $done){return}
  $wait=[Diagnostics.Stopwatch]::StartNew()
  while(!(Test-Path -LiteralPath $request)){
     if($wait.Elapsed.TotalMinutes -gt 15){throw 'No owned guest phase requested'}
     Start-Sleep -Milliseconds 250
  }
  $p=Join-Path $media $name
  $r=[ordered]@{stage=$stage;file=$name;hash=$null;authenticode=$null;publisher=$null;
     timestamped=$null;fileVersion=$null;executed=$false;installerExit=$null;error=$null}
  try {
    if(!(Test-Path -LiteralPath $p)){throw 'Pinned Microsoft standalone executable absent before installation'}
    $r.hash=(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash
    if($r.hash -ne $sha){throw 'Pinned Microsoft standalone executable SHA mismatch'}
    $sig=Get-AuthenticodeSignature -LiteralPath $p
    $r.authenticode=$sig.Status.ToString()
    $r.publisher=$sig.SignerCertificate.Subject
    $r.timestamped=($null -ne $sig.TimeStamperCertificate)
    $r.fileVersion=(Get-Item -LiteralPath $p).VersionInfo.FileVersion
    if($sig.Status -ne 'Valid' -or $r.publisher -notmatch '(?:^|,\s*)CN=Microsoft Corporation(?:,|$)'){
       throw 'Authenticode is not Valid for Microsoft Corporation in the actual fresh Windows 10 lab; installer will not run.'
    }
    $proc=Start-Process -FilePath $p -ArgumentList $argsExact -PassThru -WindowStyle Hidden
    $r.executed=$true
    if(!$proc.WaitForExit(160000)){throw 'Signed Microsoft installer has not returned in this lab'}
    $r.installerExit=$proc.ExitCode
  } catch {$r.error=$_.Exception.Message}
  Record ('result-'+$stage+'.json') $r
}
Record 'admin-ready.json' @{identity='built-in SYSTEM in isolated evaluation lab';noUserCodeExecution=$true;limitedTo='two immutable Microsoft binaries'}
Install-One 'vc' 'VC_redist.x64.exe' '9C02C9ED120F671B900E6B9471D890E3B2414117A7E53F4AE2E855466FA2B7C9' @('/install','/quiet','/norestart')
Install-One 'wv' 'MicrosoftEdgeWebView2RuntimeInstallerX64.exe' '45769D66809A9652050F8A91AB5329881B65CC4123FE7C733841DEEFBEF91BF6' @('/silent','/install')
