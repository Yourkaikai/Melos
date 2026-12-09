$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';$PSNativeCommandUseErrorActionPreference=$false
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted'){throw 'Hosted runner only.'}
$work=Join-Path $env:RUNNER_TEMP 'melos-spike5-focus-private'
$logs=Join-Path $env:RUNNER_TEMP 'melos-spike5-focus-evidence'
New-Item -ItemType Directory -Path $work,$logs | Out-Null
function Say([string]$s){
   Write-Host $s
   $s | Add-Content -LiteralPath (Join-Path $logs 'summary.txt') -Encoding utf8
   $s | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
}
function ExitGood([string]$s){if($LASTEXITCODE -ne 0){throw "$s, error $LASTEXITCODE."}}
function Demand([bool]$value,[string]$why){if(!$value){throw $why};Say "PASS $why"}
$vswhere=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs=(& $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath|Select-Object -First 1)
if(!$vs){throw 'No x64 native desktop compiler.'}
& (Join-Path $vs 'Common7\Tools\Launch-VsDevShell.ps1') -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
$trace=Join-Path $work 'Spike5OwnedTrace.exe'
$dll=Join-Path $work 'AuditTransientSentinel.dll'
$fixture=Join-Path $work 'SyntheticOnly.exe'
$projection=Join-Path $env:WindowsSdkDir "Include\$(([string]$env:WindowsSDKVersion).TrimEnd('\'))\cppwinrt"
$fixtureSource=Join-Path $env:GITHUB_WORKSPACE 'known-fixture-source'
$origin=(& git -C $fixtureSource rev-parse HEAD).Trim()
Demand ($origin -eq '532caab7dad55cd17b2d8ff1805a4ad04f674ddf') 'separate native media test publisher pinned to tested source'
$observer=Join-Path (Split-Path $PSScriptRoot) 'no-webview-audit'
Push-Location $work
try{
   & cl.exe /nologo /MT /O2 /EHsc /std:c++20 (Join-Path $observer 'TraceAudit.cpp') /link ('/OUT:'+$trace) advapi32.lib tdh.lib
   ExitGood 'build the same owned trace observer'
   & cl.exe /nologo /MT /O2 /LD (Join-Path $observer 'CanaryDll.cpp') /link ('/OUT:'+$dll)
   ExitGood 'build the observer positive control'
   & cl.exe /nologo /MT /O2 /EHsc /std:c++20 /D_WIN32_WINNT=0x0A00 ('/I'+$projection) (Join-Path $fixtureSource 'experiments\v2\native-footprint\WinMediaFixture.cpp') /link ('/OUT:'+$fixture) windowsapp.lib runtimeobject.lib
   ExitGood 'build the isolated native media test publisher'
}finally{Pop-Location}
$zip=Join-Path $work 'pinned-official.zip'
Invoke-WebRequest 'https://github.com/Yourkaikai/Melos/releases/download/V1.4.2/Melos-V1.4.2-win-x64.zip' -OutFile $zip -MaximumRetryCount 2
$wanted='61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
Demand ((Get-Item -LiteralPath $zip).Length -eq 149991708 -and (Get-FileHash -LiteralPath $zip).Hash -eq $wanted) 'exact official V1.4.2 x64 portable SHA256 and size match published values'
$out=Join-Path $work 'official'
Expand-Archive -LiteralPath $zip -DestinationPath $out
$app=@(Get-ChildItem -LiteralPath $out -Recurse -Filter AFMediaBar.exe -File)
Demand ($app.Count -eq 1 -and $app[0].VersionInfo.FileMajorPart -eq 1 -and $app[0].VersionInfo.FileMinorPart -eq 4 -and $app[0].VersionInfo.FileBuildPart -eq 2) 'release executable is V1.4.2'
$launcher=$app[0].FullName;$appDir=$app[0].DirectoryName
Demand (Test-Path -LiteralPath (Join-Path $appDir 'Assets\Focus\focus.html')) 'release includes the actual local Focus renderer assets'
$files=@(Get-ChildItem -LiteralPath $appDir -Filter '*webview*' -File|ForEach-Object Name)
Say "Browser-related package files are not by themselves usage evidence: $($files -join ', ')."
$etl=Join-Path $work 'private.etl';$events=Join-Path $work 'private.tsv'
$marker=Join-Path $work 'private-ui.json'
$name='MelosV2Spike5-'+[guid]::NewGuid().ToString('N')
& $trace --start $name $etl|Out-Host
ExitGood 'start same ETW kernel process/image session'
$failure=''
try{
   $control=(& $trace --canary $dll | Out-String);ExitGood 'transient library and descendant canary'
   $id=[regex]::Match($control,'parent=(\d+) child=(\d+)')
   if(!$id.Success){throw 'Canary did not disclose its own two PIDs.'}
   $cp=[int]$id.Groups[1].Value;$cc=[int]$id.Groups[2].Value
   $shell=Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
   & $shell -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File (Join-Path $PSScriptRoot 'DriveFocusUi.ps1') -Exe $launcher -Marker $marker -Fixture $fixture -PrivateTmp $work
   ExitGood 'real packaged UI drive'
}catch{$failure=$_.Exception.Message}
finally{
   $stats=(& $trace --stop $name|Out-String);$rc=$LASTEXITCODE
   Say ($stats.Trim())
   Demand ($rc -eq 0 -and $stats -match 'eventsLost=0 logBuffersLost=0 realTimeBuffersLost=0 buffersWritten=[1-9]') 'no lost ETW capture records'
}
if($failure){throw $failure}
$decoded=(& $trace --read $etl $events|Out-String);$rc=$LASTEXITCODE
Say ($decoded.Trim())
Demand ($rc -eq 0 -and $decoded -match 'code=0 eventsLost=0 buffersLost=0 .*decodeErrors=0') 'same observer decodes complete Process/Image trace'
$rows=@(Import-Csv -LiteralPath $events -Delimiter ([char]9) -Header Kind,Tick,Pid,Parent,Name,FocusMarker | ForEach-Object{
  [pscustomobject]@{Kind=$_.Kind;Tick=[long]$_.Tick;Pid=[int]$_.Pid;Parent=[int]$_.Parent;Name=$_.Name;FocusMarker=[int]$_.FocusMarker}
})
Demand (@($rows|Where-Object {$_.Kind -eq 'I' -and $_.Pid -eq $cp -and $_.Name -eq 'audittransientsentinel.dll'}).Count -ge 1 -and
        @($rows|Where-Object {$_.Kind -eq 'S' -and $_.Pid -eq $cc -and $_.Parent -eq $cp}).Count -eq 1) 'the positive canaries for transient load and child are confirmed'
$ui=Get-Content -LiteralPath $marker -Raw|ConvertFrom-Json
Demand ($ui.focusInvoked -and $ui.focusLargeWindow -and [long]$ui.clickUtc -gt [long]$ui.aliveFrom) 'operator path was the actual large Focus window, not just package inspection'
$root=@($rows|Where-Object {$_.Kind -eq 'S' -and $_.Pid -eq $ui.appPid -and $_.Name -eq 'afmediabar.exe'})
Demand ($root.Count -eq 1) 'the tested release PID exists in the observed ETW process-start events'
$appMod=@($rows|Where-Object {$_.Kind -eq 'I' -and $_.Pid -eq $ui.appPid -and $_.Name -match 'webview2|embeddedbrowserwebview'})
$browser=@($rows|Where-Object {$_.Kind -eq 'S' -and $_.Name -eq 'msedgewebview2.exe' -and
        ($_.Parent -eq $ui.appPid -or $_.FocusMarker -eq 1)})
$before=@($appMod|Where-Object Tick -lt ([long]$ui.clickUtc))
$after=@($appMod|Where-Object Tick -ge ([long]$ui.clickUtc))
$childrenBefore=@($browser|Where-Object Tick -lt ([long]$ui.clickUtc))
$childrenAfter=@($browser|Where-Object Tick -ge ([long]$ui.clickUtc))
$data=[ordered]@{
   release='V1.4.2 portable';archiveSha256=$wanted;version=(Get-Item -LiteralPath $launcher).VersionInfo.FileVersion;
   id=$ui.appPid;focusInvoked=$ui.focusInvoked;ownFullWindow=$ui.focusLargeWindow;
   beforeMappedWebViewNames=@($before.Name|Sort-Object -Unique);afterMappedWebViewNames=@($after.Name|Sort-Object -Unique);
   attributedBrowserStartsBeforeFocus=$childrenBefore.Count;attributedBrowserStartsAfterFocus=$childrenAfter.Count;
   browserStartsAfter=@($childrenAfter|ForEach-Object{[pscustomobject]@{pid=$_.Pid;parentPid=$_.Parent;privateFocusProfileMarker=($_.FocusMarker -eq 1)}});
   etw=$decoded.Trim()
}
$data|ConvertTo-Json -Depth 6|Set-Content -LiteralPath (Join-Path $logs 'contrast.json') -Encoding utf8
Say "WebView module names before: $($data.beforeMappedWebViewNames -join ', '); after: $($data.afterMappedWebViewNames -join ', '). Attributed msedgewebview2.exe starts before=$($childrenBefore.Count) after=$($childrenAfter.Count)."
Demand (@($appMod|Where-Object Name -eq 'webview2loader.dll').Count -ge 1 -and $childrenAfter.Count -gt 0) 'released Focus actually loads the native WebView2 loader and launches attributable WebView2 Runtime'
Say 'This proves real usage in the released Focus path with the runtime present, not startup behavior with the runtime uninstalled or all shipped UI paths.'
