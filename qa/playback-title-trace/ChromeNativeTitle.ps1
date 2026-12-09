param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REF -cne 'refs/heads/qa/real-playback-endpoint-20261209'){throw 'Disposable QA-only runner'}
$sourceRoot=(Resolve-Path 'qa/real-playback-endpoint').Path
$run=Join-Path $env:RUNNER_TEMP 'melos-isolated-title-observation'
$null=New-Item -ItemType Directory $Evidence,$run
dotnet build qa/playback-title-trace/NativeBrowserSnapshot/NativeBrowserSnapshot.csproj -c Release -o (Join-Path $run 'native-smtc')
if($LASTEXITCODE){throw 'Independent Windows native metadata probe did not build'}
$src=(Get-Content -LiteralPath (Join-Path $sourceRoot 'ChromeTransport.ps1') -Raw).Replace([string]([char]13)+[char]10,[string][char]10)
$old='    throw "Exact owned official release desktop card title not visible: $song"'
$replacement=@'
    # When the expected title is not visible, distinguish a browser/SMTC lag from a non-updating window;
    # observe only synthetic titles on owned apps, and do not treat a label absence as a failed browser action.
    try {
        $native=@(& dotnet (Join-Path $PSScriptRoot 'native-smtc/MelosQaBrowserNativeSnapshot.dll'))
        $browser=GetBrowser
        $windows=@(OwnWindows $owner | ForEach-Object{
            $w=$_
            $labels=@($w.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)|Where-Object{
                $_.Current.Name -match '^MelosQA-Tone-(Alpha|Beta)' -or $_.Current.AutomationId -in @('PlayButton','NextButton','PreviousButton','CloseButton')
            }|ForEach-Object{@{Name=if($_.Current.Name -match 'MelosQA'){[string]$_.Current.Name}else{''};
                Id=[string]$_.Current.AutomationId;Offscreen=$_.Current.IsOffscreen;Enabled=$_.Current.IsEnabled}})
            @{Handle=$w.Current.NativeWindowHandle;Offscreen=$w.Current.IsOffscreen;Class=$w.Current.ClassName;FixtureNodes=$labels}
        })
        $data=@{ expected=$song; ownedBrowserActual=$browser; windowsSmtcSynthetic=($native[-1]|ConvertFrom-Json); ownedMelosWindows=$windows }
        Say ('CARD_TITLE_NATIVE_3_WAY '+($data|ConvertTo-Json -Depth 10 -Compress))
    }catch{Say ('CARD_TITLE_OBSERVATION_INCOMPLETE '+$_.Exception.Message)}
    throw "Exact owned official release desktop card title not visible: $song"
'@
if([regex]::Matches($src,[regex]::Escape($old)).Count -ne 1){throw 'No exact trace location found; instrument only the isolated QA entry'}
$src=$src.Replace($old,$replacement)
$baseLine='    $summary.direct=Pair $alpha $false'
$baseProbe=@'
    $summary.direct=Pair $alpha $false
    try {
        $before=@(& dotnet (Join-Path $PSScriptRoot 'native-smtc/MelosQaBrowserNativeSnapshot.dll'))
        if($LASTEXITCODE){throw 'Native baseline reader failed'}
        Say ("BROWSER_SNAPSHOT_BASELINE endpoint="+$env:QA_AUDIO_VARIANT+" "+$before[-1])
    } catch{Say ('BROWSER_SNAPSHOT_BASELINE_UNVERIFIED '+$_.Exception.Message)}
'@
if([regex]::Matches($src,[regex]::Escape($baseLine)).Count -ne 1){throw 'Known independent baseline location changed'}
$src=$src.Replace($baseLine,$baseProbe)
$script=Join-Path $run 'observe-title.ps1'
$src|Set-Content -LiteralPath $script -Encoding utf8
Copy-Item -LiteralPath @((Join-Path $sourceRoot 'chrome-fixture.html'),(Join-Path $sourceRoot 'chrome-local.mjs')) -Destination $run
& $script -Evidence $Evidence
$result=Get-Content -LiteralPath (Join-Path $Evidence 'native-chrome.json') -Raw|ConvertFrom-Json
if(!$result.direct){throw 'Native baseline to this experimental run did not start'}
Write-Host ("QA independent verdict, not a blanket pass: "+($result|Select-Object complete,stoppedAt|ConvertTo-Json -Compress))
exit 0
