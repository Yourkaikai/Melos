param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REF -cne 'refs/heads/qa/real-playback-endpoint-20261209'){throw 'Disposable QA-only runner'}
$sourceRoot=(Resolve-Path 'qa/real-playback-endpoint').Path
$temp=Join-Path $env:RUNNER_TEMP 'melos-isolated-single-track-soak'
$null=New-Item -ItemType Directory $temp
$source=(Get-Content -LiteralPath (Join-Path $sourceRoot 'ChromeTransport.ps1') -Raw).Replace([string]([char]13)+[char]10,[string][char]10)
# Reuse tested exact official download, approved source, native close, and memory/CPU witnesses.
# Start with a continuously playing, natively attributed track; this distinct resource experiment is
# NOT gated on successful next/previous or allowed to silently erase any failed transport sample.
$first=$source.IndexOf('    $null=GetBrowser pause' + [char]10 + '    $null=Pair $alpha $true' + [char]10 + '    $plans=@(',[StringComparison]::Ordinal)
$last=$source.IndexOf('    if($SwitchBrowser){$summary.sourceSwitch=TestSourceSwitch $melos $alpha}',[StringComparison]::Ordinal)
if($first -lt 0 -or $last -le $first){throw 'Known traversal boundary moved; refuse to touch production, inspection needed.'}
$body=@'
    $null=Pair $alpha $false
    $summary.complete=$true
    Say 'MEASUREMENT_ONLY: original official card is displaying the signed browser currently advancing one known local track. Transport assertions belong to independent runs.'
'@
$oneTrack=$source.Substring(0,$first)+$body+[char]10+$source.Substring($last)
$script=Join-Path $temp 'isolated-soak.ps1'
$oneTrack | Set-Content -LiteralPath $script -Encoding utf8
Copy-Item -LiteralPath @((Join-Path $sourceRoot 'chrome-fixture.html'),(Join-Path $sourceRoot 'chrome-local.mjs')) -Destination $temp
& $script -Soak -Evidence $Evidence
if($LASTEXITCODE){exit $LASTEXITCODE}
