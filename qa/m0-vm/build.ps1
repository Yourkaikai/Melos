[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('test','package')][string]$Stage)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$false
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or $env:MELOS_QA_TREE -cnotmatch '^[0-9a-f]{40}$') { throw 'Missing disposable runner and source provenance.' }
$work=$env:MELOS_QA_WORK;$root=$env:MELOS_QA_SOURCE;$logs=$env:MELOS_QA_EVIDENCE
$solution=Join-Path $root 'src\AFMediaBar.slnx'
$project=Join-Path $root 'src\AFMediaBar\AFMediaBar.csproj'
$publish=Join-Path $work 'publish-private'
$package=Join-Path $work 'package-private'
$marker=Join-Path $work 'restore-complete.txt'
function Dot([string[]]$arglist){
  & dotnet @arglist
  if($LASTEXITCODE -ne 0){throw "dotnet $($arglist[0]) failed: $LASTEXITCODE."}
}
function TrxCounter($node,[string]$name){ return [int]$node.GetAttribute($name) }
Push-Location $root
try{
  if ((git rev-parse 'HEAD^{tree}').Trim() -cne $env:MELOS_QA_TREE) { throw 'Checkout tree changed before build.' }
  if (-not (Test-Path -LiteralPath $marker -PathType Leaf)) {
    Dot @('restore',$solution,'-r','win-x64')
    $env:MELOS_QA_TREE | Set-Content -LiteralPath $marker -Encoding ascii
  }
  if($Stage -eq 'test'){
    $trx=Join-Path $work 'private-test-results'
    New-Item -Path $trx -ItemType Directory | Out-Null
    Dot @('build',$solution,'-c','Release','--no-restore','-p:ContinuousIntegrationBuild=true','-p:BuildInParallel=false')
    # dotnet defaults to VSTest; the repo's solution includes the MSTest project.
    & dotnet test $solution -c Release --no-build --no-restore --logger trx --results-directory $trx
    $exitStatus=$LASTEXITCODE
    $cases=@(Get-ChildItem -LiteralPath $trx -Filter '*.trx' -Recurse -File)
    $counts=@(foreach($testRun in $cases) {
      [xml]$d=Get-Content -LiteralPath $testRun.FullName -Raw
      $c=$d.SelectSingleNode("//*[local-name()='ResultSummary']/*[local-name()='Counters']")
      if(!$c){throw 'MSTest results are missing counters.'}
      [pscustomobject]@{
        total=(TrxCounter $c 'total');executed=(TrxCounter $c 'executed');
        passed=(TrxCounter $c 'passed');failed=(TrxCounter $c 'failed');notExecuted=(TrxCounter $c 'notExecuted');
        errors=(TrxCounter $c 'error');timeout=(TrxCounter $c 'timeout');aborted=(TrxCounter $c 'aborted');
      }
    })
    $sum=[ordered]@{exitStatus=$exitStatus;testRuns=$cases.Count}
    foreach($k in @('total','executed','passed','failed','notExecuted','errors','timeout','aborted')){
      $sum[$k]=[int](($counts | Measure-Object -Property $k -Sum).Sum)
    }
    $sum | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $logs 'mstest-counts.json') -Encoding utf8
    $report="MSTest on exact locked tree: total $($sum.total); executed $($sum.executed); passed $($sum.passed); failed $($sum.failed); not executed $($sum.notExecuted); native exit $exitStatus."
    Write-Host $report
    $report | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
    if($exitStatus -ne 0 -or $cases.Count -lt 1 -or $sum.passed -lt [int]$env:MELOS_QA_MIN_TESTS -or $sum.passed -ne $sum.executed -or $sum.executed -ne $sum.total -or $sum.errors -ne 0 -or $sum.timeout -ne 0 -or $sum.aborted -ne 0) {
      throw 'Full MSTest failed or reported less coverage than the acceptance lock.'
    }
  } else {
    Dot @('publish',$project,'-c','Release','-r','win-x64','--self-contained','true','--no-restore','-p:ContinuousIntegrationBuild=true','-p:BuildInParallel=false','-o',$publish)
    $buildScript=Join-Path $root 'installer\build-installer.ps1'
    & $buildScript -SkipPublish -EnsureIscc -PublishDir $publish -OutputDir $package
    $setups=@(Get-ChildItem -LiteralPath $package -Filter 'Melos-Setup-*.exe' -File)
    if($setups.Count -ne 1){throw 'Expected one private candidate setup, not an old or ambiguous build.'}
    $setup=$setups[0]
    $bin=Get-Item -LiteralPath (Join-Path $publish 'AFMediaBar.exe')
    $hash=(Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $expected=((Get-Content -LiteralPath (Join-Path $package 'installer-sha256.txt') -Raw).Trim() -split '\s+')[0]
    if($hash -cne $expected){throw 'Candidate setup does not match the checksum just written by the build.'}
    $shaBin=(Get-FileHash -LiteralPath $bin.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    [ordered]@{
      runId=$env:GITHUB_RUN_ID;runAttempt=$env:GITHUB_RUN_ATTEMPT;sourceTree=$env:MELOS_QA_TREE;
      setupName=$setup.Name;setupBytes=$setup.Length;setupSHA256=$hash;
      setupAuthenticode=(Get-AuthenticodeSignature -LiteralPath $setup.FullName).Status.ToString();
      publishedExeSHA256=$shaBin;publishedExeBytes=$bin.Length;
      publishedPEVersion=$bin.VersionInfo.FileVersion;publishedProductVersion=$bin.VersionInfo.ProductVersion
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $logs 'package-provenance.json') -Encoding utf8
    $report="Private installer SHA256 $hash; private published executable SHA256 $shaBin; no candidate files leave this runner."
    Write-Host $report
    $report | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
  }
}finally{ Pop-Location }
