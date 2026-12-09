param([int]$AppPid,[ValidateSet('fresh','upgraded','post-soak','recovered-official-v142')][string]$Phase,[string]$Evidence)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $AppPid -lt 1) { throw 'Hosted CI only.' }
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$root=[Windows.Automation.AutomationElement]::RootElement
$property=[Windows.Automation.AutomationElement]
$processRule=New-Object Windows.Automation.PropertyCondition($property::ProcessIdProperty,[int]$AppPid)
$searchRule=New-Object Windows.Automation.PropertyCondition($property::AutomationIdProperty,'SearchInput')
$deadline=[DateTime]::UtcNow.AddSeconds(27)
$found=$null
do {
  $wins=$root.FindAll([Windows.Automation.TreeScope]::Children,$processRule)
  foreach($window in $wins){
    try{
      $candidate=$window.FindFirst([Windows.Automation.TreeScope]::Descendants,$searchRule)
      if($candidate -and !$window.Current.IsOffscreen -and !$candidate.Current.IsOffscreen){ $found=$candidate;break }
    }catch [Windows.Automation.ElementNotAvailableException]{}
  }
  if(!$found){Start-Sleep -Milliseconds 500}
}while(!$found -and [DateTime]::UtcNow -lt $deadline)
if(!$found){ throw "No visible Settings SearchInput in candidate PID $AppPid; GUI has not passed." }
$pattern=$found.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
if($pattern.Current.IsReadOnly){throw 'Settings search unexpectedly read-only.'}
$pattern.SetValue('lyrics')
Start-Sleep -Milliseconds 500
if($pattern.Current.Value -cne 'lyrics'){throw 'Settings search did not accept the synthetic value.'}
$msg="GUI ($Phase): verified visible Settings and editable SearchInput in candidate PID $AppPid."
Write-Host $msg
$msg | Add-Content -LiteralPath (Join-Path $Evidence 'ui-evidence.txt') -Encoding UTF8
