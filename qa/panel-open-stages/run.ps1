param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'This intentionally instrumented build is GitHub-hosted Windows QA only.'
}
git diff --exit-code 87de4b108e848b898929a6796325bde43242093b HEAD -- src tests installer
if ($LASTEXITCODE) { throw 'Origin has changed product code, cannot attribute exact baseline' }
$repo=(Get-Location).Path
$changes=(Resolve-Path 'qa/panel-open-stages/instrument.py').Path
New-Item -ItemType Directory -Force -Path $Evidence | Out-Null
$temp=Join-Path $env:RUNNER_TEMP ('distinct-stage-diagnostic-' + [guid]::NewGuid().ToString('N'))
git worktree add --detach $temp HEAD
if ($LASTEXITCODE) { throw 'Could not create disposable isolated worktree' }
try {
    Push-Location $temp
    try {
        & python $changes apply $temp
        if ($LASTEXITCODE) { throw 'Expected source anchors changed; do not extrapolate' }
        git diff --stat -- src
        dotnet build qa/idle-ui-native/NativeIdle.csproj -c Release -o diagnostic-bin
        if ($LASTEXITCODE) { throw 'Instrumented diagnostic build failed' }
        $all='qa/idle-ui-native/run.ps1'
        $once='qa/idle-ui-native/one-instrumented-run.generated.ps1'
        $content=[IO.File]::ReadAllText((Join-Path $temp $all))
        $expected="@('cold','template-warm','template-warm','cold','cold','template-warm')"
        if (!$content.Contains($expected)) { throw 'Known supervisor modes drifted' }
        $content.Replace($expected,"@('cold')") | Set-Content -LiteralPath $once -Encoding utf8NoBOM
        $env:MELOS_QA_PANEL_BOUNDARIES=Join-Path $Evidence 'stages.ndjson'
        & $once -Probe ./diagnostic-bin/NativeIdle.exe -Evidence $Evidence -PanelStartup
        & python $changes report $env:MELOS_QA_PANEL_BOUNDARIES (Join-Path $Evidence 'stage-summary.json')
        if ($LASTEXITCODE) { throw 'No complete phase markers or expected diagnostic stages were lost' }
    } finally { Pop-Location }
} finally {
    Remove-Item Env:MELOS_QA_PANEL_BOUNDARIES -ErrorAction SilentlyContinue
    git worktree remove --force $temp
    git diff --exit-code -- src tests installer
    if ($LASTEXITCODE) { throw 'The selected product tree must remain untouched' }
}
