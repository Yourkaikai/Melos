param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference='Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$env:RUNNER_TEMP) {
    throw 'Only permitted on disposable GitHub-hosted runner with owned test media.'
}
git diff --exit-code 87de4b108e848b898929a6796325bde43242093b HEAD -- src tests installer
if ($LASTEXITCODE) { throw 'Released source differs before experiments' }
$project='qa/idle-ui-native/NativeIdle.csproj'
$instrument=(Resolve-Path 'qa/panel-palette/instrument.py').Path
$oldModes="@('cold','template-warm','template-warm','cold','cold','template-warm')"
$original='qa/idle-ui-native/run.ps1'
$one='qa/idle-ui-native/palette-one-process.generated.ps1'
$supervisor=[IO.File]::ReadAllText((Resolve-Path $original).Path)
if (!$supervisor.Contains($oldModes)) { throw 'Required pinned fixture modes drifted' }
$supervisor.Replace($oldModes,"@('cold')") | Set-Content -LiteralPath $one -Encoding utf8NoBOM
$root=Join-Path $env:RUNNER_TEMP ('native-palette-bin-'+[guid]::NewGuid().ToString('N'))
$temp=Join-Path $env:RUNNER_TEMP ('own-palette-batch-worktree-'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root,$Evidence -Force | Out-Null
$made=$false
try {
    dotnet build $project -c Release -p:PublishReadyToRun=false -p:PublishReadyToRunComposite=false -o (Join-Path $root 'stock')
    if ($LASTEXITCODE) { throw 'Stock diagnostic host did not build' }
    git worktree add --detach $temp HEAD
    if ($LASTEXITCODE) { throw 'Could not create throwaway QA worktree' }
    $made=$true
    Push-Location $temp
    try {
        & python $instrument $temp
        if ($LASTEXITCODE) { throw 'Failed to isolate one exact source edit' }
        $changed=@(git diff --name-only -- src tests installer)
        if ($changed.Count -ne 1 -or $changed[0] -ne 'src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.Appearance.cs') {
            throw 'Unexpected source drift in variant'
        }
        git diff -- src
        dotnet build $project -c Release -p:PublishReadyToRun=false -p:PublishReadyToRunComposite=false -o (Join-Path $root 'batch')
        if ($LASTEXITCODE) { throw 'Batch diagnostic host did not build' }
    } finally { Pop-Location }

    if ((Get-FileHash (Join-Path $root 'stock/AFMediaBar.dll')).Hash -eq (Get-FileHash (Join-Path $root 'batch/AFMediaBar.dll')).Hash) {
        throw 'Diagnostic stock and batch binaries must be independent'
    }
    $results=[Collections.Generic.List[object]]::new()
    $k=0
    $semanticErrors=$false
    foreach ($kind in @('semantic-stock','semantic-batch','stock','batch','batch','stock','stock','batch','batch','stock','stock','batch')) {
        $semantic=$kind.StartsWith('semantic-')
        if ($semantic) { $kind=$kind.Substring('semantic-'.Length) }
        elseif ($semanticErrors) { break }
        else { $k++ }
        $key=if($semantic){'semantic-'+$kind}else{'{0:D2}-{1}' -f $k,$kind}
        $dir=Join-Path $Evidence $key
        New-Item -ItemType Directory -Path $dir -Force | Out-Null
        $probe=Join-Path $root "$kind/NativeIdle.exe"
        $env:MELOS_QA_PALETTE_ARM=$kind
        if ($semantic) {
            $env:MELOS_QA_PALETTE_SEMANTICS='true'
            $env:MELOS_QA_PALETTE_IMAGE_DIR=$dir
        } else {
            Remove-Item Env:MELOS_QA_PALETTE_SEMANTICS -ErrorAction SilentlyContinue
            Remove-Item Env:MELOS_QA_PALETTE_IMAGE_DIR -ErrorAction SilentlyContinue
        }
        $result='pass'
        try { & $one -Probe $probe -Evidence $dir -PanelStartup }
        catch {
            $result=$_.Exception.Message
            if ($semantic) { $semanticErrors=$true }
            Write-Output "PALETTE_CASE $key inconclusive: $result"
        }
        $results.Add([ordered]@{key=$key;kind=$kind;semantics=$semantic;result=$result})
    }
    $results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $Evidence 'records.json') -Encoding utf8NoBOM
    & python qa/panel-palette/report.py $Evidence
    if ($LASTEXITCODE) { throw 'Paired window/popup equivalence and physical input prerequisites failed; no performance conclusion' }
} finally {
    if ($made) { git worktree remove --force $temp }
    Remove-Item -LiteralPath $one -ErrorAction SilentlyContinue -Force
    Remove-Item -LiteralPath $root -Force -Recurse -ErrorAction SilentlyContinue
    Remove-Item Env:MELOS_QA_PALETTE_ARM -ErrorAction SilentlyContinue
    Remove-Item Env:MELOS_QA_PALETTE_SEMANTICS -ErrorAction SilentlyContinue
    Remove-Item Env:MELOS_QA_PALETTE_IMAGE_DIR -ErrorAction SilentlyContinue
    git diff --exit-code -- src tests installer
    if ($LASTEXITCODE) { throw 'Source is not clean after disposable experiment' }
}
