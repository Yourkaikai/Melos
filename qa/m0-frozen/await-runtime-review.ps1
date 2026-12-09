$ErrorActionPreference='Stop';$PSNativeCommandUseErrorActionPreference=$false
if($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_REPOSITORY -ne 'Yourkaikai/Melos' -or $env:GITHUB_REF -ne 'refs/heads/qa/melos-m0-package-acceptance-20261209') {throw 'Wrong runner/repository.'}
$ev=$env:MELOS_QA_EVIDENCE
$identity=Get-Content -LiteralPath $env:MELOS_M0_FROZEN_MANIFEST -Raw | ConvertFrom-Json
function VerifyStagedBytes{
  if((Get-FileHash $env:MELOS_M0_FROZEN_INSTALLER -Algorithm SHA256).Hash.ToLowerInvariant() -cne $identity.setupSHA256 -or (Get-FileHash $env:MELOS_M0_FROZEN_PORTABLE -Algorithm SHA256).Hash.ToLowerInvariant() -cne $identity.portableSHA256){throw 'Original held package changed.'}
}
VerifyStagedBytes
# The private runner keeps the exact bytes. It awaits only a QA lead-reviewed exact Git commit, not an executable or arbitrary payload.
$uri='https://github.com/Yourkaikai/Melos.git'
$ours='refs/heads/qa/melos-m0-package-acceptance-20261209'
$branchTip=$null;$reviewed=$null
$timer=[Diagnostics.Stopwatch]::StartNew()
$path='qa/m0-frozen/runtime-review-lock.json'
while($timer.Elapsed.TotalMinutes -lt 26){
  & git fetch --quiet --no-tags --depth=8 $uri $ours
  if($LASTEXITCODE -eq 0){
    $branchTip=(& git rev-parse FETCH_HEAD).Trim()
    & git merge-base --is-ancestor $env:GITHUB_SHA $branchTip
    if($LASTEXITCODE -eq 0){
      $payload=@(& git show ('$REF:'+$path).Replace('$REF',$branchTip) 2>$null)
      if($LASTEXITCODE -eq 0 -and $payload.Count -gt 0){
        $row=($payload -join [Environment]::NewLine)|ConvertFrom-Json
        if($row.ownerApproved -eq $true -and $row.schema -eq 1 -and $row.exact -cmatch '^[0-9a-f]{40}$' -and $row.entry -ceq 'qa/m0-runtime/Run-ExactPackage.ps1'){
          $reviewed=$row;break
        }
      }
    }
  }
  Start-Sleep -Seconds 25
}
if(!$reviewed){throw 'Independent runtime/soak could not be run: no exact approved harness lock was made available; installer proof remains independent.'}
$commit=$reviewed.exact
& git fetch --quiet --no-tags --depth=1 $uri $commit
if($LASTEXITCODE -ne 0 -or (& git rev-parse FETCH_HEAD).Trim() -cne $commit){throw 'Approved QA helper ref unavailable or changed.'}
$tree=@(& git ls-tree -r $commit -- qa/m0-runtime)
if($LASTEXITCODE -ne 0 -or $tree.Count -lt 1 -or $tree.Count -gt 22){throw 'Unexpected QA helper file count.'}
foreach($entry in $tree){
  if($entry -cnotmatch '^100644 blob [0-9a-f]{40}\tqa/m0-runtime/[A-Za-z0-9_.-]+\.(ps1|js|html|py|md|json|cs|csproj)$'){throw 'QA helper contains an unapproved file type/tree shape.'}
}
$zip=Join-Path $env:RUNNER_TEMP 'm0-runtime-reviewed-scripts.zip'
$folder=Join-Path $env:RUNNER_TEMP 'm0-runtime-reviewed-scripts'
& git archive -o $zip --format=zip $commit -- qa/m0-runtime
if($LASTEXITCODE -ne 0){throw 'Could not extract exact reviewed helper tree.'}
Expand-Archive -LiteralPath $zip -DestinationPath $folder
[ordered]@{runId=$env:GITHUB_RUN_ID;productTree=$identity.sourceTree;setupSHA256=$identity.setupSHA256;portableSHA256=$identity.portableSHA256;reviewLock=$branchTip;runtimeHelper=$commit} |
  ConvertTo-Json | Set-Content -LiteralPath (Join-Path $ev 'runtime-custody.json') -Encoding utf8
& (Join-Path $folder $reviewed.entry)
if(!$?){throw 'Independent UI/soak QA did not complete.'}
VerifyStagedBytes
