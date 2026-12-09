param([Parameter(Mandatory=$true)][string]$BinaryRoot,[switch]$Candidate)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class StartupQaWindows {
 public delegate bool Callback(IntPtr w,IntPtr lp);
 [DllImport("user32")] static extern bool EnumWindows(Callback fn, IntPtr param);
 [DllImport("user32")] static extern bool IsWindowVisible(IntPtr w);
 [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr w,out uint pid);
 [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr w,StringBuilder s,int n);
 [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr w,StringBuilder s,int n);
 [DllImport("user32")] static extern bool EnumChildWindows(IntPtr w, Callback fn,IntPtr p);
 [DllImport("user32.dll",ExactSpelling=true)] static extern IntPtr GetDlgItem(IntPtr w, int item);
 [DllImport("user32.dll",ExactSpelling=true, SetLastError=true)] static extern bool PostMessageW(IntPtr w, uint m, IntPtr a, IntPtr b);
 [DllImport("user32.dll",ExactSpelling=true, SetLastError=true)] static extern IntPtr SendMessageTimeoutW(IntPtr w, uint m, IntPtr a, IntPtr b, uint flags, uint timeout, out UIntPtr result);
 public static readonly Dictionary<IntPtr,string> ClickAudit=new Dictionary<IntPtr,string>();
 public static void Reset(){ClickAudit.Clear();}
 static void PushOwnButton(IntPtr w) {
    var button=GetDlgItem(w,1); int tries=0;
    if(ClickAudit.TryGetValue(w,out var last)) Int32.TryParse(last.Split(':')[0],out tries);
    if(tries>=3)return;
    string outcome;
    if(tries==0 && button!=IntPtr.Zero) {
        UIntPtr reply; var sent=SendMessageTimeoutW(button,0x00F5,IntPtr.Zero,IntPtr.Zero,0x0002|0x0001,1500,out reply); // BM_CLICK on exact OK child control
        outcome="BM_CLICK="+(sent!=IntPtr.Zero)+" err="+(sent==IntPtr.Zero?Marshal.GetLastWin32Error():0);
    } else if(tries==1 && button!=IntPtr.Zero) {
        bool sent=PostMessageW(w,0x0111,new IntPtr(1),button); // WM_COMMAND/BN_CLICKED with source = exact OK control
        outcome="BN_CLICKED="+sent+" err="+(sent?0:Marshal.GetLastWin32Error());
    } else {
        bool sent=PostMessageW(w,0x0010,IntPtr.Zero,IntPtr.Zero); // title-bar close, equivalent for OK-only native modal
        outcome="WM_CLOSE="+sent+" err="+(sent?0:Marshal.GetLastWin32Error());
    }
    ClickAudit[w]=(tries+1)+": "+(last??"")+" "+outcome+" button="+button;
 }
 public static string[] Visible(int pid, bool closeDiagnostic=false) {
  var rows=new List<string>();var owned=new List<IntPtr>();
  EnumWindows((w,p)=>{ uint owner; GetWindowThreadProcessId(w,out owner);
   if(owner!=(uint)pid || !IsWindowVisible(w)) return true;
   var t=new StringBuilder(512); GetWindowText(w,t,512);var c=new StringBuilder(256);GetClassName(w,c,256);
   var line=c+"|"+t;
   if(c.ToString()=="#32770") {
     EnumChildWindows(w,(v,y)=>{var n=new StringBuilder(128);GetClassName(v,n,128);
      if(n.ToString()=="Static"){var b=new StringBuilder(1600);GetWindowText(v,b,1600);line+="|"+b;}return true;},IntPtr.Zero);
     if(closeDiagnostic && (t.ToString()=="Melos could not start"||t.ToString()=="Melos 无法启动"||t.ToString()=="Melos 無法啟動"))owned.Add(w);
   }
   rows.Add(line);return true;},IntPtr.Zero);
  foreach(var w in owned)PushOwnButton(w); return rows.ToArray();
 }
}
'@
$exe=(Get-ChildItem -Path $BinaryRoot -Filter AFMediaBar.exe -File -Recurse | Select-Object -First 1).FullName
if(!$exe){throw 'No packaged AFMediaBar.exe'}
$payload=Split-Path $exe
$root=Join-Path $env:RUNNER_TEMP ('melos-first-start-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $root | Out-Null
function Open-Melos([string]$data,[string[]]$arguments=@()){
 $pi=[Diagnostics.ProcessStartInfo]::new($exe)
 $pi.UseShellExecute=$false;$pi.WorkingDirectory=$payload
 $pi.Environment['AFMEDIABAR_DATA_DIR']=$data
 foreach($arg in $arguments){$pi.ArgumentList.Add($arg)}
 [Diagnostics.Process]::Start($pi)
}
function Observe($app,[int]$ms,[string]$data,[switch]$waitForStartup){
 [StartupQaWindows]::Reset();$w=[Collections.Generic.HashSet[string]]::new();$stop=[Diagnostics.Stopwatch]::StartNew()
 do{
   $app.Refresh()
   if($app.HasExited){break}
   foreach($v in @([StartupQaWindows]::Visible($app.Id,$true))){[void]$w.Add($v)}
   if($waitForStartup -and $stop.ElapsedMilliseconds -gt 7000 -and (Test-Path (Join-Path $data 'logs\app.log'))){break}
   Start-Sleep -Milliseconds 125
 }while($stop.ElapsedMilliseconds -lt $ms)
 $app.Refresh();$code=if($app.HasExited){$app.ExitCode.ToString('X8')}else{$null}
 [PSCustomObject]@{exited=$app.HasExited;exitHex=$code;windows=@($w);finalWindows=if($app.HasExited){@()}else{@([StartupQaWindows]::Visible($app.Id,$false))};clickLog=@([StartupQaWindows]::ClickAudit.Values);durationMs=$stop.ElapsedMilliseconds}
}
function Stop-Own($app){if($null -eq $app){return}try{if(!$app.HasExited){$app.Kill($true);[void]$app.WaitForExit(5000)}}catch{ }finally{$app.Dispose()}}
function Summarize($case,$data,$ob,$secondary=$null){
 $cpath=Join-Path $data 'logs\crash.log';$apath=Join-Path $data 'logs\app.log'
 $cr=if(Test-Path $cpath){[IO.File]::ReadAllText($cpath)}else{''}
 $select=@($cr -split '\r?\n' | Where-Object {$_ -match '(^\[CRASH\]|^ExceptionType:|^HResult:|^InnerException\[)' } | Select-Object -First 6)
 [PSCustomObject]@{case=$case;os=[Environment]::OSVersion.Version.ToString();processIs64=[Environment]::Is64BitProcess;host=$env:ImageOS;envelope=$ob;secondary=$secondary;appLog=(Test-Path $apath);crashLog=(Test-Path $cpath);crashSummary=$select}
}
$results=@()
$cases=@('healthy','incompleteWpf','invalidHostConfig','incompletePE','invalidHostConfigBackground','invalidHostConfigLogBlocked')
Write-Host ("Windows startup QA: os={0} ui={1} session={2} candidate={3}" -f [Environment]::OSVersion.Version,[Environment]::UserInteractive,[Diagnostics.Process]::GetCurrentProcess().SessionId,$Candidate)
foreach($case in $cases){
 $data=Join-Path $root $case
 New-Item -ItemType Directory $data | Out-Null
 $modified=$null;$from=$null;$to=$null;$app=$null;$second=$null
 try{
   if($case -eq 'incompletePE'){
      # Only a truncated throwaway copy, like an incomplete download. The validated release remains untouched.
      $badDir=Join-Path $root 'partial-download'
      New-Item -ItemType Directory $badDir | Out-Null
      $partial=Join-Path $badDir 'AFMediaBar.exe'
      $prefix=[byte[]]::new(512);$stream=[IO.File]::OpenRead($exe)
      try{[void]$stream.Read($prefix,0,$prefix.Length)}finally{$stream.Dispose()}
      [IO.File]::WriteAllBytes($partial,$prefix)
      $pi=[Diagnostics.ProcessStartInfo]::new($partial);$pi.UseShellExecute=$false;$pi.Environment['AFMEDIABAR_DATA_DIR']=$data
      try{$app=[Diagnostics.Process]::Start($pi);$obs=Observe $app 5000 $data}catch{
         $cause=$_.Exception.GetBaseException()
         $obs=[pscustomobject]@{started=$false;errorType=$cause.GetType().FullName;nativeError=if($cause -is [ComponentModel.Win32Exception]){$cause.NativeErrorCode}else{$null}}
      }
      $results+=Summarize $case $data $obs
      continue
   } elseif($case.StartsWith('invalidHostConfig')){
      if($case -eq 'invalidHostConfigLogBlocked'){[IO.File]::WriteAllText((Join-Path $data 'logs'),'QA only: block log directory')}
      $modified=Join-Path $payload 'appsettings.json'
      if(Test-Path $modified){throw 'Refusing to replace pre-existing config'}
      [IO.File]::WriteAllText($modified,'{ deliberate synthetic invalid QA document')
   } elseif($case -eq 'incompleteWpf'){
      $name='PresentationNative_cor3.dll'
      $from=Join-Path $payload $name;$to=$from+'.qa-held'
      if(!(Test-Path $from)){throw "Expected packaged file missing: $name"}
      [IO.File]::Move($from,$to)
   }
   if($case -eq 'invalidHostConfigBackground'){$app=Open-Melos $data @('--startup')}else{$app=Open-Melos $data}
   if($case -eq 'healthy'){
     $ob=Observe $app 22000 $data -waitForStartup
     if(!$ob.exited){
       $second=Open-Melos $data;$s2=Observe $second 7000 $data
       $after=Observe $app 7000 $data
       $extra=[PSCustomObject]@{second=$s2;originalAfterManualRelaunch=$after}
     } else {$extra=$null}
     $results+=Summarize $case $data $ob $extra
   } else {
     $ob=Observe $app 15000 $data
     $results+=Summarize $case $data $ob
   }
 } finally {Stop-Own $second;Stop-Own $app;if($to -and (Test-Path $to)){[IO.File]::Move($to,$from)};if($modified -and (Test-Path $modified)){[IO.File]::Delete($modified)}}
}
foreach($result in $results) {Write-Host ('QA_RESULT '+ ($result | ConvertTo-Json -Depth 8 -Compress))}
if($results[0].envelope.exited -or !$results[0].appLog -or $results[0].secondary.second.exitHex -ne '00000000' -or $results[0].secondary.originalAfterManualRelaunch.exited){throw 'Healthy-control or normal second-instance behavior not established'}

if($Candidate){
 foreach($name in @('incompleteWpf','invalidHostConfig','invalidHostConfigLogBlocked')){
   $row=$results | Where-Object case -eq $name
   $dialogs=@($row.envelope.windows | Where-Object {$_ -match '^#32770\|Melos could not start\|'})
   if(!$row.envelope.exited -or $row.envelope.exitHex -eq '00000000' -or $dialogs.Count -ne 1){throw "Expected one manual failure dialog and original non-zero termination in $name"}
   if($dialogs[0] -notmatch 'Error code: 0x[0-9A-F]{8}' -or $dialogs[0] -notmatch 'stopped during:'){throw "Missing stage or code in $name"}
   if($name -eq 'incompleteWpf' -and $dialogs[0] -notmatch 'required library'){throw "Missing loader-specific advice"}
   if($name -like 'invalidHostConfig*' -and $dialogs[0] -notmatch 'read as JSON'){throw "Missing configuration-specific description"}
   if($name -eq 'invalidHostConfigLogBlocked'){
      if($row.crashLog -or $dialogs[0] -notmatch 'could not be saved' -or $dialogs[0] -match 'Diagnostic saved'){throw "Falsely claimed to save log"}
   }elseif(!$row.crashLog -or $dialogs[0] -notmatch 'crash\.log'){throw "No original crash evidence"}
 }
 $bg=$results | Where-Object case -eq 'invalidHostConfigBackground'
 if(!$bg.crashLog -or !$bg.envelope.exited -or $bg.envelope.exitHex -eq '00000000' -or @($bg.envelope.windows | Where-Object {$_ -match 'Melos could not start'}).Length){throw "Background startup must stay quiet while preserving diagnostics"}
 $pe=$results | Where-Object case -eq 'incompletePE'
 if($pe.envelope.started -or $pe.crashLog -or $pe.appLog){throw "Loader-rejected executable should not enter Melos"}
}
