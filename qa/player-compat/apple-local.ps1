param($Apps,[string]$Wav,[string]$Evidence)
$ErrorActionPreference='Stop'
if($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true' -or
    !(Test-Path -LiteralPath $Wav -PathType Leaf) -or !($Wav.StartsWith($env:RUNNER_TEMP+'\',[StringComparison]::OrdinalIgnoreCase))){throw 'Only the runner-owned WAV is permitted'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class AppleQaWindow {
 [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr h);
 [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
}
'@
$ae=[Windows.Automation.AutomationElement]
$children=[Windows.Automation.TreeScope]::Children
$desc=[Windows.Automation.TreeScope]::Descendants
$truth=[Windows.Automation.Condition]::TrueCondition
$roots={ foreach($a in $Apps){$c=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,[int]$a.Id);$ae::RootElement.FindAll($children,$c)} }
$window=$null
foreach($a in $Apps){
  $a.Refresh()
  if($a.MainWindowHandle -and $a.MainWindowTitle){$window=$a;break}
}
$out=[ordered]@{started=[bool]$window;dialog=$null;importAttempted=$false;importedTitle=$false;playedFromAlbum=$false;blocked=$null}
if(!$window){$out.blocked='No visible owned Apple Music window';return $out}
function OwnedFocus([intptr]$h){
 $null=[AppleQaWindow]::SetForegroundWindow($h);Start-Sleep -Milliseconds 250
 return [AppleQaWindow]::GetForegroundWindow() -eq $h
}
function Names($w){
 return @($w.FindAll($desc,$truth)|Select-Object -First 180|ForEach-Object {if($_.Current.Name){$_.Current.Name.Substring(0,[Math]::Min(100,$_.Current.Name.Length))}}|Sort-Object -Unique)
}
try {
 $nodes=@(& $roots)
 $out.ui=@($nodes|ForEach-Object {Names $_}|Sort-Object -Unique)
 if(!(OwnedFocus $window.MainWindowHandle)){throw 'Cannot verify that Apple Music is the active window'}
 [Windows.Forms.SendKeys]::SendWait('^o') # Apple documents Ctrl+O for Import.
 $until=[DateTime]::UtcNow.AddSeconds(6);$sub=$false
 do{
  foreach($w in @(& $roots)){
   if($w.Current.ClassName -ne '#32770'){continue}
   $c=[Windows.Automation.PropertyCondition]::new($ae::AutomationIdProperty,'1148')
   $edit=$w.FindFirst($desc,$c)
   $ok=$w.FindFirst($desc,[Windows.Automation.PropertyCondition]::new($ae::AutomationIdProperty,'1'))
   $value=$null;$inv=$null
   if($edit -and $ok -and $edit.TryGetCurrentPattern([Windows.Automation.ValuePattern]::Pattern,[ref]$value) -and $ok.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$inv)){
     $out.dialog=$w.Current.Name;$out.importAttempted=$true;$value.SetValue($Wav);$inv.Invoke();$sub=$true;break
   }
  }
  if(!$sub){Start-Sleep -Milliseconds 300}
 }while(!$sub -and [DateTime]::UtcNow -lt $until)
 if(!$sub){throw 'No verified Apple-owned Import file dialog after documented Ctrl+O; no start-screen prompts were accepted'}
 Start-Sleep -Seconds 4
 $song=$null
 for($i=0;$i -lt 3 -and !$song;$i++){
   foreach($w in @(& $roots)){
     foreach($el in @($w.FindAll($desc,$truth)|Select-Object -First 850)){
       if($el.Current.Name -match 'MelosQA-Tone-Alpha' -and !$el.Current.IsOffscreen){$song=$el;break}
     }
     if($song){break}
     $recent=$w.FindFirst($desc,[Windows.Automation.PropertyCondition]::new($ae::NameProperty,'Recently Added'))
     if(!$recent){$recent=$w.FindFirst($desc,[Windows.Automation.PropertyCondition]::new($ae::NameProperty,'Songs'))}
     $inv=$null;$sel=$null
     if($recent -and $recent.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern,[ref]$sel)){$sel.Select()}
     elseif($recent -and $recent.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$inv)){$inv.Invoke()}
   }
   if(!$song){Start-Sleep -Seconds 1}
 }
 if(!$song){throw 'Import dialog was submitted but no visible fixture title was found in Apple Music'}
 $out.importedTitle=$true;$out.songElement=$song.Current.Name
 $inv=$null
 if($song.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$inv)){$inv.Invoke();$out.playAttempted=$true}
 elseif(OwnedFocus $window.MainWindowHandle){$song.SetFocus();[Windows.Forms.SendKeys]::SendWait('{ENTER}');$out.playAttempted=$true}
 $out.note='Command initiation is not playback proof. Inspect fixture SMTC observations separately.'
} catch{$out.blocked=$_.Exception.Message}
finally{$out|ConvertTo-Json -Depth 8|Set-Content -LiteralPath (Join-Path $Evidence 'apple-local.json')}
return $out
