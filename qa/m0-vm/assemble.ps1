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
$seen=@{}
foreach($o in $overlays) {
  if ($o.name -cnotmatch '^[a-zA-Z0-9._-]{1,36}$' -or $o.approvedTip -cnotmatch '^[0-9a-f]{40}$' -or $o.approvedTip -eq $lock.updaterBase -or $seen.ContainsKey($o.approvedTip)) { throw 'Each approved production overlay must be named, pinned, and unique.' }
  $seen[$o.approvedTip]=$true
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
