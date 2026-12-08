[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('fast-gates','idle-40min')][string]$Lane)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or $env:GITHUB_REPOSITORY -ne 'Yourkaikai/Melos' -or $env:GITHUB_REF -ne 'refs/heads/qa/melos-m0-vm-acceptance-20261209' -or $env:GITHUB_EVENT_NAME -ne 'push') {
  throw 'This is only for the isolated QA branch on disposable first-party GitHub-hosted Windows runners.'
}
$lock=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'candidate-lock.json') -Raw | ConvertFrom-Json -Depth 12
if ($lock.schemaVersion -ne 1 -or $lock.approved -ne $true -or $lock.releaseBase -cnotmatch '^[0-9a-f]{40}$' -or $lock.updaterBase -cnotmatch '^[0-9a-f]{40}$') { throw 'The candidate lock must explicitly approve immutable Git commit SHAs.' }
if ($lock.minMSTest -lt 1485) { throw 'A lock may not silently lower historical test coverage.' }
$overlays=@($lock.overlays | Where-Object { $_ })
if ($overlays.Count -gt 6) { throw 'Too many production overlays for this acceptance.' }
$seen=@{};$seenPaths=@{}
foreach($o in $overlays) {
  if ($o.name -cnotmatch '^[a-zA-Z0-9._-]{1,36}$work=Join-Path $env:RUNNER_TEMP 'melos-m0-work'
$evidence=Join-Path $env:RUNNER_TEMP 'melos-m0-evidence'
$checkout=Join-Path $work 'candidate-src'
New-Item -ItemType Directory -Path $work,$evidence | Out-Null
function GitDo([string[]]$arglist) {
  & git @arglist
  if ($LASTEXITCODE -ne 0) { throw "Git failed during $($arglist[0]); no candidate assembled." }
}
function GetGitValue([string[]]$arglist) {
  $v=@(& git @arglist)
  if ($LASTEXITCODE -ne 0 -or $v.Count -ne 1) { throw "Git did not return exactly one value during $($arglist[0])." }
  return ([string]$v[0]).Trim()
}
# Anonymous read-only clone. No auth credential, write remote operation, or submodule.
GitDo @('clone','--quiet','--filter=blob:none','--no-checkout','--no-tags','https://github.com/Yourkaikai/Melos.git',$checkout)
Push-Location $checkout
try {
  GitDo @('config','user.name','Melos acceptance runner')
  GitDo @('config','user.email','melos-qa@users.noreply.github.com')
  GitDo @('config','commit.gpgsign','false')
  GitDo @('config','core.autocrlf','false')
  $env:GIT_AUTHOR_DATE='2026-12-09T00:00:00Z'
  $env:GIT_COMMITTER_DATE='2026-12-09T00:00:00Z'
  $allApproved=@($lock.releaseBase,$lock.updaterBase)+@($overlays | ForEach-Object approvedTip)
  foreach($id in ($allApproved|Select-Object -Unique)) {
    GitDo @('fetch','--quiet','--no-tags','origin',$id)
    if ((GetGitValue @('rev-parse',($id+'^{commit}'))) -cne $id) { throw 'Fetched object is not the exact approved commit.' }
    GitDo @('merge-base','--is-ancestor',$lock.releaseBase,$id)
  }
  GitDo @('checkout','--quiet','--detach',$lock.updaterBase)
  $provenance=@(foreach($o in $overlays) {
    $paths=@($o.paths)
    # Do not hide an overlap behind a forced overwrite: every selected file must still be at the release baseline in the assembled tree.
    $preArgs=@('diff','--name-only',$lock.releaseBase,'HEAD','--')+$paths
    $prior=@(& git @preArgs)
    if($LASTEXITCODE -ne 0 -or $prior.Count -ne 0){throw "Approved overlay $($o.name) overlaps another delta; no candidate produced."}
    $diffArgs=@('diff','--name-only',$lock.releaseBase,$o.approvedTip,'--')+$paths
    $branchChanges=@(& git @diffArgs)
    if($LASTEXITCODE -ne 0 -or (Compare-Object -CaseSensitive -ReferenceObject $paths -DifferenceObject $branchChanges)){
      throw "Approved paths for $($o.name) must all be changed in the reviewed branch."
    }
    Write-Host "Applying only $($paths.Count) approved product/test paths of $($o.name) $($o.approvedTip) in the disposable clone."
    $restoreArgs=@('restore',('--source='+$o.approvedTip),'--staged','--worktree','--')+$paths
    GitDo $restoreArgs | Out-Host
    $staged=@(& git diff --cached --name-only)
    if($LASTEXITCODE -ne 0 -or (Compare-Object -CaseSensitive -ReferenceObject $paths -DifferenceObject $staged)){
      throw "Staged paths differ from the whitelist for $($o.name)."
    }
    $blobs=[ordered]@{}
    foreach($p in $paths){
      $expected=GetGitValue @('rev-parse',($o.approvedTip+':'+$p))
      $stagedBlob=GetGitValue @('rev-parse',(':'+$p))
      if($expected -cne $stagedBlob){throw 'Staged file content does not match its exact reviewed Git object.'}
      $blobs[$p]=$expected
    }
    GitDo @('commit','--quiet','-m',("QA overlay: "+$o.name+" "+$o.approvedTip)) | Out-Host
    [pscustomobject]@{name=$o.name;approvedTip=$o.approvedTip;blobSHAByPath=$blobs}
  })
  $head=GetGitValue @('rev-parse','HEAD')
  $tree=GetGitValue @('rev-parse','HEAD^{tree}')
  $actual=@(git status --porcelain=v1)
  if($LASTEXITCODE -ne 0 -or $actual.Count -gt 0) { throw 'The merged source checkout is not clean.' }
  [ordered]@{
    approvalJobCommit=$env:GITHUB_SHA;lane=$Lane;candidateHead=$head;candidateTree=$tree;
    publicLineageBase=$lock.releaseBase;updaterBase=$lock.updaterBase;selectedOverlayBlobs=$provenance;
    runId=$env:GITHUB_RUN_ID;runAttempt=$env:GITHUB_RUN_ATTEMPT
  } | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $evidence 'candidate-source.json') -Encoding utf8
  Write-Host "Candidate source tree $tree (head $head), QA lock $env:GITHUB_SHA."
  "Source: candidate tree $tree (checked-out HEAD $head)" | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
  "MELOS_QA_WORK=$work" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_SOURCE=$checkout" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_EVIDENCE=$evidence" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_TREE=$tree" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_MIN_TESTS=$($lock.minMSTest)" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "global_json=$(Join-Path $checkout 'global.json')" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8
} finally { Pop-Location }
 -or $o.approvedTip -cnotmatch '^[0-9a-f]{40}$work=Join-Path $env:RUNNER_TEMP 'melos-m0-work'
$evidence=Join-Path $env:RUNNER_TEMP 'melos-m0-evidence'
$checkout=Join-Path $work 'candidate-src'
New-Item -ItemType Directory -Path $work,$evidence | Out-Null
function GitDo([string[]]$arglist) {
  & git @arglist
  if ($LASTEXITCODE -ne 0) { throw "Git failed during $($arglist[0]); no candidate assembled." }
}
function GetGitValue([string[]]$arglist) {
  $v=@(& git @arglist)
  if ($LASTEXITCODE -ne 0 -or $v.Count -ne 1) { throw "Git did not return exactly one value during $($arglist[0])." }
  return ([string]$v[0]).Trim()
}
# Anonymous read-only clone. No auth credential, write remote operation, or submodule.
GitDo @('clone','--quiet','--filter=blob:none','--no-checkout','--no-tags','https://github.com/Yourkaikai/Melos.git',$checkout)
Push-Location $checkout
try {
  GitDo @('config','user.name','Melos acceptance runner')
  GitDo @('config','user.email','melos-qa@users.noreply.github.com')
  GitDo @('config','commit.gpgsign','false')
  GitDo @('config','core.autocrlf','false')
  $env:GIT_AUTHOR_DATE='2026-12-09T00:00:00Z'
  $env:GIT_COMMITTER_DATE='2026-12-09T00:00:00Z'
  $allApproved=@($lock.releaseBase,$lock.updaterBase)+@($overlays | ForEach-Object approvedTip)
  foreach($id in ($allApproved|Select-Object -Unique)) {
    GitDo @('fetch','--quiet','--no-tags','origin',$id)
    if ((GetGitValue @('rev-parse',($id+'^{commit}'))) -cne $id) { throw 'Fetched object is not the exact approved commit.' }
    GitDo @('merge-base','--is-ancestor',$lock.releaseBase,$id)
  }
  GitDo @('checkout','--quiet','--detach',$lock.updaterBase)
  foreach($o in $overlays) {
    Write-Host "Combining approved $($o.name) $($o.approvedTip) in the local runner only."
    GitDo @('-c','merge.conflictStyle=merge','merge','--no-ff','--no-edit',$o.approvedTip)
    GitDo @('merge-base','--is-ancestor',$o.approvedTip,'HEAD')
  }
  $head=GetGitValue @('rev-parse','HEAD')
  $tree=GetGitValue @('rev-parse','HEAD^{tree}')
  $actual=@(git status --porcelain=v1)
  if($LASTEXITCODE -ne 0 -or $actual.Count -gt 0) { throw 'The merged source checkout is not clean.' }
  [ordered]@{
    approvalJobCommit=$env:GITHUB_SHA;lane=$Lane;candidateHead=$head;candidateTree=$tree;
    publicLineageBase=$lock.releaseBase;updaterBase=$lock.updaterBase;overlays=$overlays;
    runId=$env:GITHUB_RUN_ID;runAttempt=$env:GITHUB_RUN_ATTEMPT
  } | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $evidence 'candidate-source.json') -Encoding utf8
  Write-Host "Candidate source tree $tree (head $head), QA lock $env:GITHUB_SHA."
  "Source: candidate tree $tree (checked-out HEAD $head)" | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
  "MELOS_QA_WORK=$work" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_SOURCE=$checkout" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_EVIDENCE=$evidence" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_TREE=$tree" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_MIN_TESTS=$($lock.minMSTest)" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "global_json=$(Join-Path $checkout 'global.json')" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8
} finally { Pop-Location }
 -or $o.approvedTip -eq $lock.updaterBase -or $seen.ContainsKey($o.approvedTip)) { throw 'Each approved production overlay must be named, pinned, and unique.' }
  $seen[$o.approvedTip]=$true
  $paths=@($o.paths | Where-Object { $_ })
  if ($paths.Count -lt 1 -or $paths.Count -gt 15){throw 'A production overlay must enumerate a narrow set of approved files.'}
  foreach($path in $paths){
    if ($path -cnotmatch '^(src/AFMediaBar|tests/AFMediaBar\.Layout\.Tests)/(?:[A-Za-z0-9_.-]+/)*[A-Za-z0-9_.-]+\.(cs|xaml)$work=Join-Path $env:RUNNER_TEMP 'melos-m0-work'
$evidence=Join-Path $env:RUNNER_TEMP 'melos-m0-evidence'
$checkout=Join-Path $work 'candidate-src'
New-Item -ItemType Directory -Path $work,$evidence | Out-Null
function GitDo([string[]]$arglist) {
  & git @arglist
  if ($LASTEXITCODE -ne 0) { throw "Git failed during $($arglist[0]); no candidate assembled." }
}
function GetGitValue([string[]]$arglist) {
  $v=@(& git @arglist)
  if ($LASTEXITCODE -ne 0 -or $v.Count -ne 1) { throw "Git did not return exactly one value during $($arglist[0])." }
  return ([string]$v[0]).Trim()
}
# Anonymous read-only clone. No auth credential, write remote operation, or submodule.
GitDo @('clone','--quiet','--filter=blob:none','--no-checkout','--no-tags','https://github.com/Yourkaikai/Melos.git',$checkout)
Push-Location $checkout
try {
  GitDo @('config','user.name','Melos acceptance runner')
  GitDo @('config','user.email','melos-qa@users.noreply.github.com')
  GitDo @('config','commit.gpgsign','false')
  GitDo @('config','core.autocrlf','false')
  $env:GIT_AUTHOR_DATE='2026-12-09T00:00:00Z'
  $env:GIT_COMMITTER_DATE='2026-12-09T00:00:00Z'
  $allApproved=@($lock.releaseBase,$lock.updaterBase)+@($overlays | ForEach-Object approvedTip)
  foreach($id in ($allApproved|Select-Object -Unique)) {
    GitDo @('fetch','--quiet','--no-tags','origin',$id)
    if ((GetGitValue @('rev-parse',($id+'^{commit}'))) -cne $id) { throw 'Fetched object is not the exact approved commit.' }
    GitDo @('merge-base','--is-ancestor',$lock.releaseBase,$id)
  }
  GitDo @('checkout','--quiet','--detach',$lock.updaterBase)
  foreach($o in $overlays) {
    Write-Host "Combining approved $($o.name) $($o.approvedTip) in the local runner only."
    GitDo @('-c','merge.conflictStyle=merge','merge','--no-ff','--no-edit',$o.approvedTip)
    GitDo @('merge-base','--is-ancestor',$o.approvedTip,'HEAD')
  }
  $head=GetGitValue @('rev-parse','HEAD')
  $tree=GetGitValue @('rev-parse','HEAD^{tree}')
  $actual=@(git status --porcelain=v1)
  if($LASTEXITCODE -ne 0 -or $actual.Count -gt 0) { throw 'The merged source checkout is not clean.' }
  [ordered]@{
    approvalJobCommit=$env:GITHUB_SHA;lane=$Lane;candidateHead=$head;candidateTree=$tree;
    publicLineageBase=$lock.releaseBase;updaterBase=$lock.updaterBase;overlays=$overlays;
    runId=$env:GITHUB_RUN_ID;runAttempt=$env:GITHUB_RUN_ATTEMPT
  } | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $evidence 'candidate-source.json') -Encoding utf8
  Write-Host "Candidate source tree $tree (head $head), QA lock $env:GITHUB_SHA."
  "Source: candidate tree $tree (checked-out HEAD $head)" | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
  "MELOS_QA_WORK=$work" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_SOURCE=$checkout" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_EVIDENCE=$evidence" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_TREE=$tree" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_MIN_TESTS=$($lock.minMSTest)" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "global_json=$(Join-Path $checkout 'global.json')" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8
} finally { Pop-Location }
 -or $path -match '(^|/)\.{1,2}(/|$)' -or $seenPaths.ContainsKey($path)) {
      throw 'An unrecognized, duplicate or overlapping overlay path is not allowed.'
    }
    $seenPaths[$path]=$true
  }
}
$work=Join-Path $env:RUNNER_TEMP 'melos-m0-work'
$evidence=Join-Path $env:RUNNER_TEMP 'melos-m0-evidence'
$checkout=Join-Path $work 'candidate-src'
New-Item -ItemType Directory -Path $work,$evidence | Out-Null
function GitDo([string[]]$arglist) {
  & git @arglist
  if ($LASTEXITCODE -ne 0) { throw "Git failed during $($arglist[0]); no candidate assembled." }
}
function GetGitValue([string[]]$arglist) {
  $v=@(& git @arglist)
  if ($LASTEXITCODE -ne 0 -or $v.Count -ne 1) { throw "Git did not return exactly one value during $($arglist[0])." }
  return ([string]$v[0]).Trim()
}
# Anonymous read-only clone. No auth credential, write remote operation, or submodule.
GitDo @('clone','--quiet','--filter=blob:none','--no-checkout','--no-tags','https://github.com/Yourkaikai/Melos.git',$checkout)
Push-Location $checkout
try {
  GitDo @('config','user.name','Melos acceptance runner')
  GitDo @('config','user.email','melos-qa@users.noreply.github.com')
  GitDo @('config','commit.gpgsign','false')
  GitDo @('config','core.autocrlf','false')
  $env:GIT_AUTHOR_DATE='2026-12-09T00:00:00Z'
  $env:GIT_COMMITTER_DATE='2026-12-09T00:00:00Z'
  $allApproved=@($lock.releaseBase,$lock.updaterBase)+@($overlays | ForEach-Object approvedTip)
  foreach($id in ($allApproved|Select-Object -Unique)) {
    GitDo @('fetch','--quiet','--no-tags','origin',$id)
    if ((GetGitValue @('rev-parse',($id+'^{commit}'))) -cne $id) { throw 'Fetched object is not the exact approved commit.' }
    GitDo @('merge-base','--is-ancestor',$lock.releaseBase,$id)
  }
  GitDo @('checkout','--quiet','--detach',$lock.updaterBase)
  foreach($o in $overlays) {
    Write-Host "Combining approved $($o.name) $($o.approvedTip) in the local runner only."
    GitDo @('-c','merge.conflictStyle=merge','merge','--no-ff','--no-edit',$o.approvedTip)
    GitDo @('merge-base','--is-ancestor',$o.approvedTip,'HEAD')
  }
  $head=GetGitValue @('rev-parse','HEAD')
  $tree=GetGitValue @('rev-parse','HEAD^{tree}')
  $actual=@(git status --porcelain=v1)
  if($LASTEXITCODE -ne 0 -or $actual.Count -gt 0) { throw 'The merged source checkout is not clean.' }
  [ordered]@{
    approvalJobCommit=$env:GITHUB_SHA;lane=$Lane;candidateHead=$head;candidateTree=$tree;
    publicLineageBase=$lock.releaseBase;updaterBase=$lock.updaterBase;overlays=$overlays;
    runId=$env:GITHUB_RUN_ID;runAttempt=$env:GITHUB_RUN_ATTEMPT
  } | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $evidence 'candidate-source.json') -Encoding utf8
  Write-Host "Candidate source tree $tree (head $head), QA lock $env:GITHUB_SHA."
  "Source: candidate tree $tree (checked-out HEAD $head)" | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
  "MELOS_QA_WORK=$work" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_SOURCE=$checkout" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_EVIDENCE=$evidence" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_TREE=$tree" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "MELOS_QA_MIN_TESTS=$($lock.minMSTest)" | Add-Content -LiteralPath $env:GITHUB_ENV -Encoding utf8
  "global_json=$(Join-Path $checkout 'global.json')" | Add-Content -LiteralPath $env:GITHUB_OUTPUT -Encoding utf8
} finally { Pop-Location }
