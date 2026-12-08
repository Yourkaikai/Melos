# Inspect only the launched Melos process in the disposable runner; do not read other windows.
param([int]$AppPid,[string]$Evidence)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Hosted CI only'}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root=[Windows.Automation.AutomationElement]::RootElement
$prop=[Windows.Automation.AutomationElement]
$target=New-Object Windows.Automation.PropertyCondition($prop::ProcessIdProperty,[int]$AppPid)
$search=New-Object Windows.Automation.PropertyCondition($prop::AutomationIdProperty,'SearchInput')
$deadline=[DateTime]::UtcNow.AddSeconds(22)
$found=$null
do {
  $wins=$root.FindAll([Windows.Automation.TreeScope]::Children,$target)
  foreach($w in $wins){
    try {
      $candidate=$w.FindFirst([Windows.Automation.TreeScope]::Descendants,$search)
      if($candidate){$found=$candidate;$win=$w;break}
    }catch [Windows.Automation.ElementNotAvailableException]{}
  }
  if(!$found){Start-Sleep -Milliseconds 500}
}while(!$found -and [DateTime]::UtcNow -lt $deadline)
if(!$found){throw "No Settings SearchInput found for Melos PID $AppPid in this runner session; this is not a passed GUI check."}
$vp=$found.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
$vp.SetValue('lyrics');Start-Sleep -Milliseconds 800
if($vp.Current.Value -ne 'lyrics'){throw 'Settings search field did not accept the test value.'}
$msg="GUI: Settings window '$($win.Current.Name)', class '$($win.Current.ClassName)', verified PID $AppPid; accessible edit '$($found.Current.Name)' accepted value 'lyrics'."
Write-Host $msg;$msg|Add-Content -LiteralPath (Join-Path $Evidence 'ui.txt') -Encoding UTF8
