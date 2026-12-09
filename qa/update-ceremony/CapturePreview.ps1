param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REF -cne 'refs/heads/qa/update-ceremony-native-v142-20261209' -or ![Environment]::UserInteractive){throw 'Disposable interactive runner required.'}
$root=Join-Path $env:RUNNER_TEMP 'melos-ceremony-native'
$null=New-Item -ItemType Directory -Path $root,$Evidence
$zip=Join-Path $root 'exact-release.zip'
Invoke-WebRequest -Uri 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' -OutFile $zip
$hash=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
if($hash -ne '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'){throw 'Wrong release zip.'}
Expand-Archive $zip (Join-Path $root 'release')
$exe=(Get-ChildItem (Join-Path $root 'release') -Filter AFMediaBar.exe -File -Recurse|Select-Object -First 1).FullName
$dir=Join-Path $root 'clean-config'
$null=New-Item -ItemType Directory $dir
'{"schemaVersion":2,"settings":{"interfaceLanguage":"simplifiedChinese","lyricsEnabled":false,"taskbarBarEnabled":false,"update":{"autoCheckEnabled":false,"lastSeenVersion":"V1.4.2"}}}'|Set-Content (Join-Path $dir 'settings.json') -Encoding utf8
$env:AFMEDIABAR_DATA_DIR=$dir
$firewall='Melos QA offline '+[guid]::NewGuid().ToString('n')
$null=New-NetFirewallRule -DisplayName $firewall -Program $exe -Direction Outbound -Profile Any -Action Block
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class CeremonyWindowCapture {
 [StructLayout(LayoutKind.Sequential)] public struct Point {public int X,Y;}
 [StructLayout(LayoutKind.Sequential)] public struct Rect {public int L,T,R,B;}
 [DllImport("user32")] public static extern bool SetProcessDpiAwarenessContext(IntPtr id);
 [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32")] public static extern bool ShowWindow(IntPtr h,int how);
 [DllImport("user32")] public static extern bool SetCursorPos(int x,int y);
 [DllImport("user32")] public static extern IntPtr WindowFromPoint(Point xy);
 [DllImport("user32")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32")] public static extern bool GetClientRect(IntPtr h,out Rect r);
 [DllImport("user32")] public static extern bool ClientToScreen(IntPtr h,ref Point p);
 [DllImport("user32")] public static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
 [DllImport("user32")] public static extern void mouse_event(uint flags,int dx,int dy,int data,UIntPtr extra);
 public static bool Pointer(int x,int y,int owner,int action) {
   var p=new Point{X=x,Y=y}; var h=WindowFromPoint(p);
   GetWindowThreadProcessId(h,out uint pid);
   if(pid!=(uint)owner||!SetCursorPos(x,y))return false;
   if(action!=0) mouse_event(0x800,0,0,action,UIntPtr.Zero);
   else {mouse_event(2,0,0,0,UIntPtr.Zero);mouse_event(4,0,0,0,UIntPtr.Zero);}
   return true;
 }
}
'@
[void][CeremonyWindowCapture]::SetProcessDpiAwarenessContext([IntPtr](-4))
$ae=[Windows.Automation.AutomationElement]
$owned=$null;$surface=$null
function Kids($el) {@($el.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition))}
function Visible($e){try {return $e -and !$e.Current.IsOffscreen -and !$e.Current.BoundingRectangle.IsEmpty -and $e.Current.BoundingRectangle.Width -gt 3}catch{return $false}}
function OwnedWindows {
    $c=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,$owned.Id)
    @($ae::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$c))
}
function FindControl($w,[string]$id,[string]$names='(?!)'){
    $c=[Windows.Automation.PropertyCondition]::new($ae::AutomationIdProperty,$id)
    $a=$w.FindFirst([Windows.Automation.TreeScope]::Descendants,$c)
    if($a){return $a}
    return (Kids $w|Where-Object {$_.Current.Name -match $names}|Select-Object -First 1)
}
function LookupStage($w){@(Kids $w | Where-Object {Visible $_} | ForEach-Object {$_.Current.Name} | Where-Object {$_} | Select-Object -Unique)}
function InvokeOwn($e) {
    if(!(Visible $e) -or $e.Current.ProcessId -ne $owned.Id -or !$e.Current.IsEnabled){return $false}
    $x=$null
    if($e.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$x)){$x.Invoke();return $true}
    $x=$null
    if($e.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$x)){$x.Select();return $true}
    $r=$e.Current.BoundingRectangle
    return [CeremonyWindowCapture]::Pointer([int]($r.Left+$r.Width/2),[int]($r.Top+$r.Height/2),$owned.Id,0)
}
function WaitFor([scriptblock]$condition,[int]$seconds=12) {
    $end=[DateTime]::UtcNow.AddSeconds($seconds)
    do{
        try {$out=& $condition;if($out){return $out}}catch{}
        Start-Sleep -Milliseconds 120
    }while([DateTime]::UtcNow -lt $end)
    return $null
}
function Capture($card,[string]$filename) {
    $h=[IntPtr]$card.Current.NativeWindowHandle
    $r=[CeremonyWindowCapture+Rect]::new()
    $xy=[CeremonyWindowCapture+Point]::new()
    if(![CeremonyWindowCapture]::GetClientRect($h,[ref]$r) -or ![CeremonyWindowCapture]::ClientToScreen($h,[ref]$xy)){throw 'Real WPF window crop could not be measured.'}
    $w=$r.R-$r.L;$height=$r.B-$r.T
    if($w -lt 150 -or $height -lt 100 -or $w -gt 1100 -or $height -gt 900 -or $xy.X -lt 0 -or $xy.Y -lt 0){throw ('Unexpected card setup '+$w+'x'+$height+' '+$xy.X+','+$xy.Y)}
    $bmp=[Drawing.Bitmap]::new($w,$height)
    try {
       $graphics=[Drawing.Graphics]::FromImage($bmp)
       try {$graphics.CopyFromScreen($xy.X,$xy.Y,0,0,$bmp.Size)}finally{$graphics.Dispose()}
       $bmp.Save($filename,[Drawing.Imaging.ImageFormat]::Png)
    }finally{$bmp.Dispose()}
}
function EmitStage([string]$tag,[string]$file){
    $d=[Convert]::ToBase64String([IO.File]::ReadAllBytes($file))
    Write-Host "PNG_BEGIN $tag"
    for($i=0;$i -lt $d.Length;$i+=3900){Write-Host ('PNG_STAGE_DATA '+$d.Substring($i,[Math]::Min(3900,$d.Length-$i)))}
    Write-Host "PNG_END $tag"
}
try {
    Write-Host "CEREMONY_VERSION $((Get-Item $exe).VersionInfo.ProductVersion) OS=$([Environment]::OSVersion.VersionString) sha256=$hash firewall=block"
    $owned=Start-Process $exe -WorkingDirectory (Split-Path $exe) -ArgumentList '--startup' -PassThru
    Start-Sleep -Seconds 4
    $act=Start-Process $exe -WorkingDirectory (Split-Path $exe) -PassThru
    $null=$act.WaitForExit(5000)
    $settings=WaitFor {OwnedWindows|Where-Object {(Visible $_) -and $null -ne (FindControl $_ 'SearchInput')}|Select-Object -First 1} 16
    if(!$settings){throw 'Settings did not open after valid second-instance launch.'}
    $h=[IntPtr]$settings.Current.NativeWindowHandle
    [void][CeremonyWindowCapture]::ShowWindow($h,3)
    [void][CeremonyWindowCapture]::SetForegroundWindow($h)
    $item=WaitFor {FindControl $settings 'AboutNavigationItem' '^(About & updates|关于与更新|關於與更新)$'} 10
    if(!$item -or !(InvokeOwn $item)){throw 'Tagged About nav was not actionable.'}
    $preview=WaitFor {FindControl $settings 'PreviewUpdateCardButton' '^(Preview update card|预览更新动效|預覽更新動效)$'} 12
    if(!$preview){Write-Host ('ABOUT_NAMES '+((LookupStage $settings)-join '|'));throw 'Tagged built-in preview was not found.'}
    if(!(Visible $preview)){
      $scroll=$null
      if($preview.TryGetCurrentPattern([Windows.Automation.ScrollItemPattern]::Pattern,[ref]$scroll)){$scroll.ScrollIntoView()}
      else{
        $r=$settings.Current.BoundingRectangle
        for($n=0;$n -lt 5 -and !(Visible $preview);$n++){
          [void][CeremonyWindowCapture]::Pointer([int]($r.Left+$r.Width*0.70),[int]($r.Top+$r.Height*0.7),$owned.Id,-360)
          Start-Sleep -Milliseconds 170
        }
      }
    }
    if(!(InvokeOwn $preview)){throw 'Built-in preview was not visible and actionable.'}
    $card=WaitFor {OwnedWindows|Where-Object {(Visible $_) -and $_.Current.Name -match '^Melos (Software Update|软件更新|軟體更新)$'}|Select-Object -First 1} 10
    if(!$card){throw 'Tagged native ceremony window not found.'}
    $names=@(LookupStage $card)
    Write-Host ('INVITE_VISIBLE '+($names -join '|'))
    if(!($names -match 'Motion preview|动效预览|動效預覽') -or !($names -match 'V1\.5')){throw 'Verified built-in preview badge and dummy V1.5 were not both visible. Nothing was clicked in the ceremony.'}
    # Put only an opaque neutral field between the already shown topmost card and the VM desktop.
    $surface=[Windows.Forms.Form]::new()
    $surface.FormBorderStyle=[Windows.Forms.FormBorderStyle]::None
    $surface.StartPosition=[Windows.Forms.FormStartPosition]::Manual
    $surface.Bounds=[Windows.Forms.Screen]::PrimaryScreen.Bounds
    $surface.ShowInTaskbar=$false
    $surface.BackColor=[Drawing.Color]::FromArgb(14,16,21)
    $surface.Show()
    [Windows.Forms.Application]::DoEvents()
    [void][CeremonyWindowCapture]::SetForegroundWindow([IntPtr]$card.Current.NativeWindowHandle)
    Start-Sleep -Milliseconds 600
    $invite=Join-Path $Evidence 'Melos-更新动效-01-邀请.png'
    Capture $card $invite
    EmitStage 'invitation' $invite
    $go=FindControl $card 'UpdateNowButton' '^(Update now|立即更新)$'
    $watch=[Diagnostics.Stopwatch]::StartNew()
    if(!$go -or !(InvokeOwn $go)){throw 'Only verified demo Update now was expected.'}
    $probes=@()
    foreach($time in @(800,1200,1750,2250,2650)){
       if($watch.ElapsedMilliseconds -lt $time){Start-Sleep -Milliseconds ($time-$watch.ElapsedMilliseconds)}
       $png=Join-Path $root ("candidate-"+$time+".png")
       Capture $card $png
       $samples=@(LookupStage $card)
       $first=@($samples|Where-Object {$_ -match '^\d{1,3}\s*[%％]$'}|Select-Object -First 1)
       $pct=-1
       if($first){$pct=[int]($first[0] -replace '[^\d]','')}
       $probes+=@([pscustomobject]@{png=$png;pct=$pct;dt=$watch.ElapsedMilliseconds;names=$samples})
       Write-Host ("FRAME $time pct=$pct "+($samples -join '|'))
    }
    $mid=$probes|Where-Object {$_.pct -gt 0 -and $_.pct -lt 100}|Sort-Object {[Math]::Abs($_.pct-55)}|Select-Object -First 1
    if(!$mid){$mid=$probes|Where-Object {$_.names -match '模拟加速|Simulat|校验安装包|Verifying|获取新版本'}|Sort-Object {[Math]::Abs($_.dt-1950)}|Select-Object -First 1}
    if(!$mid){throw 'No independently identifiable in-flight ceremony frame.'}
    $midFile=Join-Path $Evidence 'Melos-更新动效-02-进行中.png'
    Copy-Item $mid.png $midFile
    EmitStage 'middle' $midFile
    $complete=WaitFor { $now=@(LookupStage $card); if(($now -match 'Preview complete|动效演示完成|動效演示完成') -or ($now -match 'Replay ceremony|重播动画|重播動畫')){return ($now -join '|')} } 10
    if(!$complete){throw 'Tagged finale not observed.'}
    Write-Host ('FINALE_VISIBLE t='+$watch.ElapsedMilliseconds+' '+$complete)
    $finish=Join-Path $Evidence 'Melos-更新动效-03-完成.png'
    Capture $card $finish
    EmitStage 'finish' $finish
    @{"verifiedReleaseSha256"=$hash; "mode"="Built-in preview, outbound blocked; no actual update check, download, or install";"midObservedMs"=$mid.dt;"midVisualPercent"=$mid.pct;"finalObservedMs"=$watch.ElapsedMilliseconds} | ConvertTo-Json | Set-Content (Join-Path $Evidence 'capture-receipt.json') -Encoding utf8
}
finally {
    if($surface){$surface.Close();$surface.Dispose()}
    if($owned -and !$owned.HasExited){$owned.Kill($true)}
    Remove-NetFirewallRule -DisplayName $firewall -ErrorAction SilentlyContinue
}
