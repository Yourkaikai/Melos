param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'Build-only counterfactual requires a disposable GitHub-hosted runner.'
}
git diff --exit-code 87de4b108e848b898929a6796325bde43242093b HEAD -- src tests installer
if ($LASTEXITCODE) { throw 'Product source must be byte-identical to V1.4.2' }
$root=Join-Path $env:RUNNER_TEMP ('melos-r2r-build-qa-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
New-Item -ItemType Directory -Path $Evidence -Force | Out-Null
$project='qa/idle-ui-native/NativeIdle.csproj'
$orig='qa/idle-ui-native/run.ps1'
$one='qa/idle-ui-native/r2r-one-process.generated.ps1'
$control=[IO.File]::ReadAllText((Resolve-Path $orig).Path)
$oldModes="@('cold','template-warm','template-warm','cold','cold','template-warm')"
if (!$control.Contains($oldModes)) { throw 'Known sealed native harness mode drifted' }
$control.Replace($oldModes,"@('cold')") | Set-Content -LiteralPath $one -Encoding utf8NoBOM
$env:MELOS_QA_R2R_CONTROLS='true'
try {
    foreach ($kind in @('stock-il','readytorun')) {
        $flag=if($kind -eq 'readytorun'){'true'}else{'false'}
        $dir=Join-Path $root $kind
        dotnet publish $project -c Release -r win-x64 --self-contained false -p:PublishSingleFile=false -p:PublishReadyToRunComposite=false "-p:PublishReadyToRun=$flag" -o $dir
        if ($LASTEXITCODE) { throw "Diagnostic publish failed for $kind" }
        & python qa/panel-r2r/report.py verify $dir $kind (Join-Path $Evidence ($kind+'-build.json'))
        if ($LASTEXITCODE) { throw "Wrong .NET code kind in $kind probe/product DLL" }
    }
    $k=0
    foreach ($kind in @('stock-il','readytorun','readytorun','stock-il','stock-il','readytorun')) {
        $k++
        $folder=Join-Path $Evidence ('{0:D2}-{1}' -f $k,$kind)
        $probe=Join-Path $root "$kind/NativeIdle.exe"
        & $one -Probe $probe -Evidence $folder -PanelStartup
    }
    & python qa/panel-r2r/report.py compare $Evidence (Join-Path $Evidence 'comparison.json')
    if ($LASTEXITCODE) { throw 'Not eligible for cold-panel A/B conclusions; inspect exact raw traces' }
} finally {
    Remove-Item -LiteralPath $one -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item Env:MELOS_QA_R2R_CONTROLS -ErrorAction SilentlyContinue
}
