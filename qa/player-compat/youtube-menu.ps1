param([Diagnostics.Process]$Chrome)
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Disposable hosted Windows only'}
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class YoutubeQaWindow {
 [DllImport("user32")] public static extern bool SetForegroundWindow(IntPtr hwnd);
 [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
}
'@
$ae=[Windows.Automation.AutomationElement]
$children=[Windows.Automation.TreeScope]::Children
$desc=[Windows.Automation.TreeScope]::Descendants
$tree=[Windows.Automation.Condition]::TrueCondition
$owned=[Windows.Automation.PropertyCondition]::new($ae::ProcessIdProperty,[int]$Chrome.Id)
$roots={ $ae::RootElement.FindAll($children,$owned) }
function Items {
 foreach($root in @(& $roots)){
   foreach($el in @($root.FindAll($desc,$tree)|Select-Object -First 1000)){
       if(!$el.Current.IsOffscreen){ $el }
   }
 }
}
function UseMenuItem($el){
 $inv=$null;$expand=$null
 if($el.TryGetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$expand)){
   $expand.Expand();return $true
 }
 if($el.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$inv)){
   $inv.Invoke();return $true
 }
 return $false
}
$ret=[ordered]@{openedMenu=$false;submenu=$false;installPrompt=$false;confirmed=$false;appWindow=$false;block=$null;menuLabels=$null}
try {
 $Chrome.Refresh()
 if(!$Chrome.MainWindowHandle -or $Chrome.MainWindowTitle -notmatch 'YouTube Music'){throw 'No verified foreground owned YouTube Music Chrome window'}
 $null=[YoutubeQaWindow]::SetForegroundWindow($Chrome.MainWindowHandle)
 Start-Sleep -Milliseconds 230
 if([YoutubeQaWindow]::GetForegroundWindow() -ne $Chrome.MainWindowHandle){throw 'Chrome is not the verified focused app'}
 [Windows.Forms.SendKeys]::SendWait('%f');Start-Sleep -Milliseconds 400
 $all=@(Items)
 $menus=@($all|Where-Object {$_.Current.ControlType.ProgrammaticName -match 'MenuItem'})
 $ret.menuLabels=@($menus|ForEach-Object {$_.Current.Name}|Select-Object -Unique -First 45)
 $ret.openedMenu=$menus.Count -gt 0
 $s=$menus|Where-Object {$_.Current.Name -match '^Cast,\s*save,\s*and share'}|Select-Object -First 1
 if($s){$ret.submenu=UseMenuItem $s;Start-Sleep -Milliseconds 450}
 $item=@(Items)|Where-Object {$_.Current.Name -match '^Install YouTube Music(?:[.…]|$)'}|Select-Object -First 1
 if(!$item){throw 'Official install menu not visible through Windows UI Automation'}
 if(!(UseMenuItem $item)){throw 'Official install menu did not expose an invoke action'}
 $title=$null;$confirm=$null
 $known=@('Install','Install app','Install app?','Install YouTube Music','Install YouTube Music?','YouTube Music','music.youtube.com')
 $deadline=[DateTime]::UtcNow.AddSeconds(12)
 do {
   $seen=[Collections.Generic.List[object]]::new()
   foreach($win in @(& $roots)){
      foreach($n in $known){
        $testCond=[Windows.Automation.PropertyCondition]::new($ae::NameProperty,$n)
        foreach($item in @($win.FindAll($desc,$testCond))){
           if(!$item.Current.IsOffscreen){$seen.Add($item)}
        }
      }
   }
   $ret.promptEntries=@($seen|ForEach-Object {@{name=$_.Current.Name;type=$_.Current.ControlType.ProgrammaticName;enabled=$_.Current.IsEnabled}}|Select-Object -First 30)
   $title=$seen|Where-Object {$_.Current.Name -match '^Install (app|YouTube Music)(\?|$)'}|Select-Object -First 1
   $confirm=$seen|Where-Object {$_.Current.Name -eq 'Install' -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Button' -and $_.Current.IsEnabled}|Select-Object -First 1
   $dialog=$seen|Where-Object {$_.Current.Name -eq 'Install app' -and $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Window'}|Select-Object -First 1
   if($dialog){
     $identity=@($dialog.FindAll($desc,$truth)|Where-Object {$_.Current.Name -in @('YouTube Music','music.youtube.com')}|ForEach-Object {$_.Current.Name})
     $dButtons=@($dialog.FindAll($desc,[Windows.Automation.PropertyCondition]::new($ae::ControlTypeProperty,[Windows.Automation.ControlType]::Button)) | Where-Object {$_.Current.IsEnabled} )
     $ret.dialogButtons=@($dButtons|ForEach-Object {@{name=$_.Current.Name;offscreen=$_.Current.IsOffscreen}})
     if(($identity -contains 'music.youtube.com') -and ($identity -contains 'YouTube Music')){
       $ret.installPrompt=$true
       $confirm=$dButtons|Where-Object {$_.Current.Name -match '^(Install|Install YouTube Music|Add)
 }while([DateTime]::UtcNow -lt $deadline -and (!$title -or !$confirm))
 if(!$title -or !$confirm){throw 'Chrome did not expose an exact owned install prompt and enabled Install button'}
 $ret.installPrompt=$true
 $ret.confirmed=UseMenuItem $confirm
 if(!$ret.confirmed){throw 'Chrome install confirmation did not expose invoke'}
 Start-Sleep -Seconds 3
 $windows=@(& $roots|ForEach-Object {$_.Current.Name})
 $ret.windowTitles=$windows
 $ret.appWindow=@($windows|Where-Object {$_ -eq 'YouTube Music'}).Count -gt 0
} catch { $ret.block=$_.Exception.Message }
return $ret
}|Select-Object -First 1
     }
   }
   if(!$title -or !$confirm){Start-Sleep -Milliseconds 420}
 }while([DateTime]::UtcNow -lt $deadline -and (!$title -or !$confirm))
 if(!$title -or !$confirm){throw 'Chrome did not expose an exact owned install prompt and enabled Install button'}
 $ret.installPrompt=$true
 $ret.confirmed=UseMenuItem $confirm
 if(!$ret.confirmed){throw 'Chrome install confirmation did not expose invoke'}
 Start-Sleep -Seconds 3
 $windows=@(& $roots|ForEach-Object {$_.Current.Name})
 $ret.windowTitles=$windows
 $ret.appWindow=@($windows|Where-Object {$_ -eq 'YouTube Music'}).Count -gt 0
} catch { $ret.block=$_.Exception.Message }
return $ret
