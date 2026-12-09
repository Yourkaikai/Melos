param([Parameter(Mandatory)][ValidateSet('stock','patch')][string]$Arm)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
   $env:GITHUB_REF -cne 'refs/heads/fix/focus-paused-cue-20261209' -or
   ![Environment]::UserInteractive -or (Get-Process -Id $PID).SessionId -eq 0){ throw 'Exact disposable Windows desktop only' }

$build=Join-Path $env:RUNNER_TEMP 'paused-cue-build'
$asset='src/AFMediaBar/Assets/Focus/kinetic-stage.js'
$base='1c2a1b4689dc63c4f9fde5924b20c535921fc425'
$target=Join-Path $build 'Assets/Focus/kinetic-stage.js'
function HashAsset($path) {
    $hash=git hash-object -- $path
    if($LASTEXITCODE){throw 'Cannot establish actual loaded asset identity'}
    return $hash
}
$patchHash=git rev-parse "HEAD:$asset"
$stockHash=git rev-parse ("${base}:" + $asset)
if($LASTEXITCODE -or $patchHash -eq $stockHash -or (HashAsset $target) -cne $patchHash){
  throw 'Probe build did not contain the actual candidate asset or the candidate is unchanged'
}
if($Arm -eq 'stock'){
  # Only these exact bytes differ between A and B; no changing files in the repo or app.
  $archive=Join-Path $env:RUNNER_TEMP 'stock-lyrics-asset.zip'
  & git archive --format=zip "--output=$archive" $base $asset
  if($LASTEXITCODE){throw 'Could not restore exact stock asset locally to this probe output'}
  $extract=Join-Path $env:RUNNER_TEMP 'stock-lyrics-only'
  Expand-Archive -LiteralPath $archive -DestinationPath $extract
  Copy-Item -LiteralPath (Join-Path $extract $asset) -Destination $target -Force
  if((HashAsset $target) -cne $stockHash){throw 'Stock playback arm did not load the exact baseline asset'}
}
Write-Host "FOCUS_ASSET arm=$Arm actual=$(HashAsset $target) stock=$stockHash candidate=$patchHash"

Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class FocusPausedCueTestDesktop {
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW", SetLastError=true)]
    private static extern bool Query(uint action,uint zero,out int value,uint flags);
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW", SetLastError=true)]
    private static extern bool Change(uint action,uint zero,IntPtr value,uint flags);
    public static bool Read(){
        if(!Query(0x1042,0,out int n,0))throw new Win32Exception();
        return n!=0;
    }
    public static void Set(bool allowed){
        // Transient on this disposable guest only: never persist a Windows preference.
        if(!Change(0x1043,0,allowed ? (IntPtr)1 : IntPtr.Zero,0))throw new Win32Exception();
        if(Read()!=allowed)throw new InvalidOperationException("Could not verify Windows animation test condition.");
    }
}
'@
$before=[FocusPausedCueTestDesktop]::Read()
$out=Join-Path $env:RUNNER_TEMP 'paused-cue-evidence'
$log=Join-Path $env:RUNNER_TEMP 'paused-cue.log'
$env:AFMEDIABAR_DATA_DIR=Join-Path $env:RUNNER_TEMP ('focus-fixture-profile-'+[guid]::NewGuid().ToString('N'))
$env:WEBVIEW2_USER_DATA_FOLDER=Join-Path $env:RUNNER_TEMP ('focus-fixture-web-'+[guid]::NewGuid().ToString('N'))
Remove-Item Env:MELOS_FOCUS_ENTRY_COMPARE -ErrorAction SilentlyContinue
try {
  [FocusPausedCueTestDesktop]::Set($true)
  & dotnet (Join-Path $build 'FocusPausedCue.Probe.dll') $out 2>&1 | Tee-Object -FilePath $log
  $code=$LASTEXITCODE
  $witness=Join-Path $out 'paused-cue-result.json'
  if(!(Test-Path -LiteralPath $witness)){throw "No actual renderer evidence (exit $code): not a regression reproduction."}
  $result=Get-Content -LiteralPath $witness -Raw | ConvertFrom-Json
  if($result.geometry.width -ne 1024 -or $result.geometry.height -ne 768 -or $result.geometry.dpi -ne 96 -or
     !$result.sawFlight -or !$result.close -or $result.routedFocusClicks -ne 1 -or $result.soughtWhilePausedTo -ne 12 -or
     !$result.exactPausedTimeStayed -or $result.resumeCommands -ne 1 -or $result.midline.visibleInk -le 0 -or $result.resumed.visibleInk -le 0){
    throw 'Paired native geometry or input/readback is incomplete.'
  }
  if($Arm -eq 'stock'){
    if($code -ne 3 -or !$result.reproducedBlank -or $result.readable){throw 'Stock blank was not reproduced; do not count the candidate as verified.'}
    Write-Host 'FOCUS_STOCK_RED: real paused seek remained at 12s; two completely transparent primary lyric reads, clear translation.'
  }else{
    if($code -ne 0 -or !$result.readable -or $result.reproducedBlank){throw 'Patched real paused seek did not display genuine primary ink.'}
    Write-Host 'FOCUS_PATCH_GREEN: exact same real paused seek shows measured primary lyric ink without advancing the clock.'
  }
} finally {
  [FocusPausedCueTestDesktop]::Set($before)
  Write-Host "FOCUS_QA_ANIMATION_RESTORED=$([FocusPausedCueTestDesktop]::Read())"
}

# Aggregate success only after both the arm-specific visual assertion and desktop restoration.
# In particular, do not let the expected stock visual-red exit leak to the runner step.
exit 0
