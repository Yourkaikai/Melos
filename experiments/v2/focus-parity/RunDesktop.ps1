# One complete readback transaction on an expendable Windows guest. Never persist animation settings.
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
   $env:GITHUB_REF -cne 'refs/heads/qa/v2-focus-parity-corpus-20261209' -or
   ![Environment]::UserInteractive -or (Get-Process -Id $PID).SessionId -eq 0){ throw 'Exact disposable Windows desktop only' }
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
public static class FocusParityDesktopPolicy {
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW", SetLastError=true)]
    private static extern bool Query(uint action,uint zero,out int value,uint flags);
    [DllImport("user32.dll", EntryPoint="SystemParametersInfoW", SetLastError=true)]
    private static extern bool Change(uint action,uint zero,IntPtr value,uint flags);
    public static bool Read(){
        if(!Query(0x1042,0,out int n,0))throw new Win32Exception();
        return n!=0;
    }
    public static void Set(bool allowed){
        // Deliberately omit SPIF_UPDATEINIFILE: no preference is written to the runner profile.
        if(!Change(0x1043,0,allowed ? (IntPtr)1 : IntPtr.Zero,0))throw new Win32Exception();
        if(Read()!=allowed)throw new InvalidOperationException("failed to verify a volatile Windows animation state");
    }
}
'@
$previous=[FocusParityDesktopPolicy]::Read()
$dir=Join-Path $env:RUNNER_TEMP 'focus-parity-evidence'
$log=Join-Path $env:RUNNER_TEMP 'focus-parity-original.log'
$env:AFMEDIABAR_DATA_DIR=Join-Path $env:RUNNER_TEMP ('focus-fixture-profile-'+[guid]::NewGuid().ToString('N'))
$env:WEBVIEW2_USER_DATA_FOLDER=Join-Path $env:RUNNER_TEMP ('focus-fixture-web-'+[guid]::NewGuid().ToString('N'))
Remove-Item Env:MELOS_FOCUS_ENTRY_COMPARE -ErrorAction SilentlyContinue
try{
  [FocusParityDesktopPolicy]::Set($true)
  Write-Host "QA_ANIMATION one disposable session before=$previous enabled=$([FocusParityDesktopPolicy]::Read()); no persisted setting."
  $dll=Join-Path $env:RUNNER_TEMP 'focus-parity-build/managed/FocusParityCapture.dll'
  & dotnet $dll $dir 2>&1 | Tee-Object -FilePath $log
  $code=$LASTEXITCODE
  if(Test-Path -LiteralPath $dir){Copy-Item -LiteralPath $log (Join-Path $dir 'original.log')}
  if($code){throw "Original proof failed with $code; do not run a replacement or offscreen fallback"}
  $seen=@(Get-Content -LiteralPath (Join-Path $dir 'original-resources.ndjson') |
      ForEach-Object {($_|ConvertFrom-Json).processes} | Sort-Object id -Unique)
  if($seen.Count -lt 3){throw 'Original resource records did not include the actual render group'}
  $until=[DateTime]::UtcNow.AddSeconds(15)
  do {
    $live=@($seen|Where-Object{
      $proc=Get-Process -Id $_.id -ErrorAction SilentlyContinue
      $proc -and [Math]::Abs(($proc.StartTime.ToUniversalTime()-([DateTime]$_.startedUtc).ToUniversalTime()).TotalSeconds) -lt 0.1
    })
    if($live.Count){Start-Sleep -Milliseconds 250}
  }while($live.Count -and [DateTime]::UtcNow -lt $until)
  "same original processes still alive before native receiver: $($live.Count)" |
      Set-Content -LiteralPath (Join-Path $dir 'phase-isolation.txt')
  if($live.Count){throw 'Original process group still alive; no co-resident incomparable replay'}
  $exe=Join-Path $env:RUNNER_TEMP 'focus-parity-build/NativeReplay.exe'
  & $exe $dir 2>&1 | Tee-Object -FilePath (Join-Path $dir 'native.log')
  if($LASTEXITCODE){throw 'Native visible exact pixel transport or negative control verification failed'}
}finally{
  [FocusParityDesktopPolicy]::Set($previous)
  $proof="QA_ANIMATION restored and confirmed $([FocusParityDesktopPolicy]::Read())"
  Write-Host $proof
  if(Test-Path -LiteralPath $dir){$proof|Set-Content -LiteralPath (Join-Path $dir 'animation-restore.txt')}
}
