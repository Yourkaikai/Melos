param([string]$Exe,[string]$Marker,[string]$Fixture,[string]$PrivateTmp)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Hosted runner only.'}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
$ae=[Windows.Automation.AutomationElement]
$root=$ae::RootElement
function WaitUi([string]$why,[scriptblock]$probe,[int]$seconds=22){
  $deadline=[DateTime]::UtcNow.AddSeconds($seconds)
  do {
    $v=& $probe
    if($v) {return $v}
    Start-Sleep -Milliseconds 240
  }while([DateTime]::UtcNow -lt $deadline)
  throw "UI comparison not established: $why"
}
function ById([int]$appPid,[string]$id,[bool]$visible=$false){
  $owner=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,$appPid)
  $rule=New-Object Windows.Automation.PropertyCondition($ae::AutomationIdProperty,$id)
  foreach($w in $root.FindAll([Windows.Automation.TreeScope]::Children,$owner)){
    try {
      $a=$w.FindFirst([Windows.Automation.TreeScope]::Descendants,$rule)
      if($a -and (!$visible -or !$a.Current.IsOffscreen)) {return $a}
    }catch [Windows.Automation.ElementNotAvailableException]{}
  }
}
$env:AFMEDIABAR_DATA_DIR=Join-Path $PrivateTmp 'isolated-data'
$env:WEBVIEW2_USER_DATA_FOLDER=Join-Path $PrivateTmp 'FocusWebView2'
New-Item -ItemType Directory -Path $env:AFMEDIABAR_DATA_DIR | Out-Null
[IO.File]::WriteAllText((Join-Path $env:AFMEDIABAR_DATA_DIR 'settings.json'),
  '{"schemaVersion":2,"settings":{"lyricsEnabled":false,"launchAtStartup":false,"interfaceLanguage":"English","update":{"autoCheckEnabled":false,"lastSeenVersion":"1.4.2"}}}')
$app=Start-Process -FilePath $Exe -WorkingDirectory (Split-Path $Exe) -ArgumentList '--startup' -WindowStyle Hidden -PassThru
$aliveFrom=[DateTime]::UtcNow.ToFileTimeUtc()
Start-Sleep -Seconds 9
if($app.HasExited){throw 'Official V1.4.2 process did not stay running before UI.'}
$second=Start-Process -FilePath $Exe -WorkingDirectory (Split-Path $Exe) -WindowStyle Hidden -PassThru
if(!$second.WaitForExit(18000) -or $second.ExitCode -ne 0){throw 'Normal second launch did not activate the started official instance.'}
$text=WaitUi 'normal Settings search box' {ById $app.Id 'SearchInput' $true}
$shell=New-Object -ComObject WScript.Shell
$null=$shell.AppActivate($app.Id)
[Windows.Forms.SendKeys]::SendWait('^f')
$null=WaitUi 'Ctrl+F focuses the actual released search input' {$text.Current.HasKeyboardFocus}
$p=$text.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
$p.SetValue('panel settings')
Start-Sleep -Milliseconds 400
[Windows.Forms.SendKeys]::SendWait('{ENTER}')
$button=WaitUi 'normal panel preferences expose their Focus-mode button' {
    $found=ById $app.Id 'OpenFocusButton' $true
    if($found){$found}else{ById $app.Id 'StayOnPrimaryFocusButton' $true}
}
$basic=[ordered]@{appPid=$app.Id;aliveFrom=$aliveFrom;beforeFocus=$true;focusInvoked=$false;focusLargeWindow=$false;clickUtc=0}
$basic | ConvertTo-Json | Set-Content -LiteralPath $Marker -Encoding ascii
Write-Host 'Official settings and panel preferences reached before Focus activation.'

# The separate fixture publishes a unique synthetic session without playing audio. Nothing is sent to a real player.
$fixtureLog=Join-Path $PrivateTmp 'fixture-log.txt'
$holder=Start-Process -FilePath $Fixture -ArgumentList ('MelosSpike5Fixture-'+[guid]::NewGuid().ToString('N')) -WindowStyle Hidden -PassThru -RedirectStandardOutput $fixtureLog
$null=WaitUi 'separate synthetic MediaPlayer fixture active' {
  !$holder.HasExited -and (Test-Path -LiteralPath $fixtureLog) -and
      (@(Get-Content -LiteralPath $fixtureLog) -contains 'SYNTHETIC_SESSION_READY')
} 12
$invoke=$button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
$basic.clickUtc=[DateTime]::UtcNow.ToFileTimeUtc()
$invoke.Invoke()
$basic.focusInvoked=$true
$basic | ConvertTo-Json | Set-Content -LiteralPath $Marker -Encoding ascii
Write-Host 'Actual released Fullscreen Focus button was invoked through Windows UI Automation.'
$owner=New-Object Windows.Automation.PropertyCondition($ae::ProcessIdProperty,$app.Id)
$monitor=[Windows.Forms.Screen]::PrimaryScreen.Bounds
$cover=WaitUi 'Focus created a visible own monitor-sized window after the button' {
    foreach($w in $root.FindAll([Windows.Automation.TreeScope]::Children,$owner)){
        try {
            $g=$w.Current.BoundingRectangle
            if(!$w.Current.IsOffscreen -and $g.Width -ge 0.92*$monitor.Width -and $g.Height -ge 0.92*$monitor.Height){return $w}
        }catch [Windows.Automation.ElementNotAvailableException]{}
    }
} 15
$basic.focusLargeWindow=$true
$basic | ConvertTo-Json | Set-Content -LiteralPath $Marker -Encoding ascii
Start-Sleep -Seconds 9
if($app.HasExited){throw 'Official app exited after Focus.'}
try {
    $close=$cover.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern)
    $close.Close()
}catch {}
